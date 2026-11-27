using System.Diagnostics;
using Consensus.Core.Entities;
using Consensus.Core.Enums;
using Consensus.Core.Interfaces;
using Consensus.Core.Models;
using Consensus.Core.Repositories;
using Consensus.Core.Simulation;
using Consensus.Core.Simulation.Chain;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SimulationStatus = Consensus.Core.Enums.SimulationStatus;

namespace Consensus.Core.Services;

/// <summary>
/// Owns live simulations. Each run pairs a deterministic <see cref="SimulationEngine"/>, which
/// plans rounds in virtual time, with a playback loop that paces them for viewers: a round's
/// trace is published first, then the loop waits for the round's paced wall-clock duration
/// before planning the next. Pause, step, speed, faults and policy changes all pass through
/// this loop, so every viewer sees the same run.
/// </summary>
public sealed class SimulationService : ISimulationService, IDisposable
{
    private const int RecentRounds = 60;
    private const int RetainedFinishedRuns = 20;
    private const double MinRate = 0.1;
    private const double MaxRate = 16;
    private const double HeartbeatMs = 1000;

    private static readonly HashSet<TraceKind> LoggedKinds =
    [
        TraceKind.FaultApplied, TraceKind.FaultCleared, TraceKind.NewView, TraceKind.Reorg, TraceKind.SafetyViolation,
        TraceKind.Slash, TraceKind.Flagged, TraceKind.PrivateRelease, TraceKind.Election, TraceKind.PolicyChanged,
        TraceKind.Equivocation
    ];

    private static readonly HashSet<string> VotePhases = ["prepare", "commit", "attest", "vote", "view-change"];

    private readonly ILogger<SimulationService> _logger;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly bool _persistToDb;
    private readonly Dictionary<Guid, Runtime> _runs = new();
    private readonly object _lock = new();

    public SimulationService(
        ILogger<SimulationService> logger,
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration)
    {
        _logger = logger;
        _scopeFactory = scopeFactory;
        _persistToDb = !bool.TryParse(configuration["Simulation:PersistToDb"], out var flag) || flag;
    }

    public event EventHandler<SimulationStatusChangedEventArgs>? SimulationStatusChanged;
    public event EventHandler<RoundCompletedEventArgs>? RoundCompleted;
    public event EventHandler<ClockChangedEventArgs>? ClockChanged;

    public async Task<SimulationRun> CreateSimulationAsync(CreateSimulationRequest request)
    {
        var errors = request.Validate().ToList();
        if (!SimulationFactory.Supported.Contains(request.Algorithm))
            errors.Add($"Consensus algorithm {request.Algorithm} is not implemented");
        if (errors.Count > 0)
            throw new ArgumentException($"Invalid simulation parameters: {string.Join(", ", errors)}");

        var seed = request.RandomSeed ?? Random.Shared.Next(1, int.MaxValue);
        var nodeIds = Enumerable.Range(0, request.NodeCount).Select(_ => Guid.NewGuid()).ToList();
        var engine = SimulationFactory.CreateEngine(request, seed, nodeIds);
        var config = engine.Context.Config;
        var now = DateTime.UtcNow;

        var configuration = new Dictionary<string, object>(request.AlgorithmConfiguration)
        {
            ["labMode"] = request.LabMode,
            ["policies"] = engine.DescribePolicies().ToDictionary(p => p.Key, p => (object)p.Value)
        };
        if (request.Faults.Count > 0) configuration["faults"] = request.Faults;

        var simulation = new SimulationRun
        {
            Id = Guid.NewGuid(),
            Name = request.Name,
            ConsensusAlgorithm = request.Algorithm,
            NodeCount = request.NodeCount,
            ByzantineNodeCount = engine.Context.Nodes.Count(n => n.Byzantine),
            DurationSeconds = request.DurationSeconds,
            NetworkTopology = request.NetworkTopology,
            BlockTimeMs = (int)config.BlockTimeMs,
            TransactionsPerBlock = config.TxPerBlock,
            NetworkLatencyMs = (int)config.LatencyMs,
            RandomSeed = seed,
            MaxRounds = config.MaxRounds,
            Status = SimulationStatus.Ready,
            CreatedAt = now,
            UpdatedAt = now,
            Configuration = configuration,
            TraceHeader = TraceJson.Serialize(engine.Header),
            EngineVersion = SimulationFactory.EngineVersion
        };
        simulation.Nodes = engine.Context.Nodes.Select(n =>
        {
            var (x, y) = engine.Context.Network.Position(n.Index);
            return new Node
            {
                Id = n.Id,
                Name = n.Name,
                Status = NodeStatus.Online,
                ConsensusAlgorithm = request.Algorithm,
                IsActive = true,
                IsByzantine = n.Byzantine,
                ComputationalPower = (int)Math.Round(n.Power),
                StakeAmount = (decimal)n.Stake,
                ReputationScore = 100m,
                SimulationRunId = simulation.Id,
                CreatedAt = now,
                UpdatedAt = now,
                LastSeen = now,
                Configuration = new Dictionary<string, object>
                {
                    ["index"] = n.Index,
                    ["behavior"] = n.Byzantine ? n.Behavior : "honest",
                    ["x"] = x,
                    ["y"] = y
                }
            };
        }).ToList();

        var runtime = new Runtime(simulation, engine)
        {
            VirtualCapMs = request.MaxRounds == null && request.DurationSeconds > 0 ? request.DurationSeconds * 1000.0 : 0
        };
        lock (_lock)
        {
            _runs[simulation.Id] = runtime;
            TrimFinishedRuns();
        }

        await PersistCreatedAsync(runtime);
        OnStatusChanged(simulation);
        _logger.LogInformation("Created {Protocol} simulation {SimulationId} (seed {Seed}, {Nodes} nodes)",
            engine.Protocol.ShortName, simulation.Id, seed, request.NodeCount);
        return simulation;
    }

    public async Task<bool> StartSimulationAsync(Guid simulationId)
    {
        var runtime = Find(simulationId);
        if (runtime == null) return false;
        lock (runtime.Gate)
        {
            if (runtime.Simulation.Status != SimulationStatus.Ready) return false;
            runtime.Simulation.Status = runtime.Paused ? SimulationStatus.Paused : SimulationStatus.Running;
            runtime.Simulation.StartedAt = DateTime.UtcNow;
            runtime.Simulation.UpdatedAt = DateTime.UtcNow;
            runtime.Loop = Task.Run(() => RunAsync(runtime));
        }
        await PersistStatusAsync(runtime);
        OnStatusChanged(runtime.Simulation);
        return true;
    }

    public Task<bool> StopSimulationAsync(Guid simulationId)
    {
        var runtime = Find(simulationId);
        if (runtime == null || runtime.IsFinished) return Task.FromResult(false);

        if (runtime.Simulation.Status == SimulationStatus.Ready)
        {
            runtime.Simulation.Status = SimulationStatus.Stopped;
            runtime.Simulation.CompletedAt = DateTime.UtcNow;
            runtime.IsFinished = true;
            _ = PersistCompletedAsync(runtime);
            OnStatusChanged(runtime.Simulation);
            return Task.FromResult(true);
        }

        runtime.Cancellation.Cancel();
        runtime.Wake.Release();
        return Task.FromResult(true);
    }

    public Task<SimulationRun?> GetSimulationAsync(Guid simulationId) =>
        Task.FromResult(Find(simulationId)?.Simulation);

    public Task<IEnumerable<SimulationRun>> GetSimulationsAsync()
    {
        lock (_lock)
        {
            return Task.FromResult<IEnumerable<SimulationRun>>(_runs.Values.Select(r => r.Simulation).ToList());
        }
    }

    public async Task<bool> DeleteSimulationAsync(Guid simulationId)
    {
        var runtime = Find(simulationId);
        if (runtime == null) return false;
        await StopSimulationAsync(simulationId);
        if (runtime.Loop != null)
        {
            try { await runtime.Loop.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception ex) { _logger.LogDebug(ex, "Loop for {SimulationId} did not stop cleanly", simulationId); }
        }
        lock (_lock) _runs.Remove(simulationId);
        return true;
    }

    public Task<SimulationMetrics?> GetSimulationMetricsAsync(Guid simulationId)
    {
        var runtime = Find(simulationId);
        if (runtime == null) return Task.FromResult<SimulationMetrics?>(null);

        Dictionary<string, object> metrics;
        int up;
        lock (runtime.EngineLock)
        {
            metrics = runtime.Engine.GetMetrics();
            up = runtime.Engine.Context.Nodes.Count(n => !n.Down);
        }
        var sim = runtime.Simulation;
        return Task.FromResult<SimulationMetrics?>(new SimulationMetrics
        {
            TotalNodes = sim.NodeCount,
            ActiveNodes = up,
            ConsensusRounds = Convert.ToInt32(metrics["rounds"]),
            TotalBlocks = Convert.ToInt32(metrics["blocks"]),
            AverageBlockTime = Convert.ToDouble(metrics["avgBlockTimeMs"]),
            TotalTransactions = Convert.ToInt32(metrics["transactions"]),
            NetworkLatency = sim.NetworkLatencyMs,
            FaultTolerance = metrics.TryGetValue("faultTolerance", out var ft) ? Convert.ToDouble(ft) : 0,
            ThroughputTps = Convert.ToDouble(metrics["throughputTps"]),
            Engine = metrics
        });
    }

    public async Task<bool> PauseSimulationAsync(Guid simulationId)
    {
        var runtime = Find(simulationId);
        if (runtime == null) return false;
        lock (runtime.Gate)
        {
            if (runtime.Simulation.Status is not (SimulationStatus.Running or SimulationStatus.Ready)) return false;
            runtime.Paused = true;
            if (runtime.Simulation.Status == SimulationStatus.Running) runtime.Simulation.Status = SimulationStatus.Paused;
        }
        runtime.Wake.Release();
        await PersistStatusAsync(runtime);
        OnStatusChanged(runtime.Simulation);
        return true;
    }

    public async Task<bool> ResumeSimulationAsync(Guid simulationId)
    {
        var runtime = Find(simulationId);
        if (runtime == null) return false;
        lock (runtime.Gate)
        {
            if (!runtime.Paused || runtime.IsFinished) return false;
            runtime.Paused = false;
            if (runtime.Simulation.Status == SimulationStatus.Paused) runtime.Simulation.Status = SimulationStatus.Running;
        }
        runtime.Wake.Release();
        await PersistStatusAsync(runtime);
        OnStatusChanged(runtime.Simulation);
        return true;
    }

    public async Task<bool> StepSimulationAsync(Guid simulationId)
    {
        var runtime = Find(simulationId);
        if (runtime == null || runtime.IsFinished) return false;
        if (runtime.Simulation.Status == SimulationStatus.Ready)
        {
            runtime.Paused = true;
            runtime.StepRequested = true;
            return await StartSimulationAsync(simulationId);
        }
        if (!runtime.Paused) return false;
        runtime.StepRequested = true;
        runtime.Wake.Release();
        return true;
    }

    public Task<bool> SetPlaybackAsync(Guid simulationId, double? rate, bool? autoPace, bool? batch)
    {
        var runtime = Find(simulationId);
        if (runtime == null || runtime.IsFinished || rate.HasValue && !double.IsFinite(rate.Value)) return Task.FromResult(false);
        lock (runtime.Gate)
        {
            if (rate.HasValue) runtime.UserRate = Math.Clamp(rate.Value, MinRate, MaxRate);
            if (autoPace.HasValue) runtime.AutoPace = autoPace.Value;
            if (batch.HasValue) runtime.Batch = batch.Value;
        }
        runtime.Wake.Release();
        PublishClock(runtime, runtime.Position, runtime.Paused);
        return Task.FromResult(true);
    }

    public Task<bool> InjectFaultAsync(Guid simulationId, FaultCommand command)
    {
        var runtime = Find(simulationId);
        if (runtime == null || runtime.IsFinished || !FaultTypes.All.Contains(command.Type)) return Task.FromResult(false);
        lock (runtime.EngineLock) runtime.Engine.EnqueueFault(command);
        return Task.FromResult(true);
    }

    public Task<bool> SetPolicyAsync(Guid simulationId, string key, double value)
    {
        var runtime = Find(simulationId);
        if (runtime == null || runtime.IsFinished) return Task.FromResult(false);
        lock (runtime.EngineLock) return Task.FromResult(runtime.Engine.EnqueuePolicy(key, value));
    }

    public TheatreSnapshot? GetTheatreSnapshot(Guid simulationId, int maxRounds = 30)
    {
        var runtime = Find(simulationId);
        if (runtime == null) return null;
        List<RoundTrace> rounds;
        Dictionary<string, object> metrics;
        lock (runtime.EngineLock)
        {
            rounds = runtime.Recent.Skip(Math.Max(0, runtime.Recent.Count - maxRounds)).ToList();
            metrics = runtime.Engine.GetMetrics();
        }
        return new TheatreSnapshot(simulationId, runtime.Simulation.Status.ToString(), runtime.Engine.Header, rounds,
            runtime.Clock, metrics);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (var runtime in _runs.Values)
            {
                runtime.Cancellation.Cancel();
                runtime.Wake.Release();
            }
        }
    }

    private async Task RunAsync(Runtime runtime)
    {
        var ct = runtime.Cancellation.Token;
        var simulation = runtime.Simulation;
        string? failure = null;
        try
        {
            await PersistGenesisAsync(runtime);
            PublishClock(runtime, 0, runtime.Paused);

            while (!ct.IsCancellationRequested)
            {
                if (runtime.Engine.Finished || (runtime.VirtualCapMs > 0 && runtime.Engine.Now >= runtime.VirtualCapMs)) break;
                if (runtime.Paused && !runtime.StepRequested)
                {
                    PublishClock(runtime, runtime.Position, paused: true);
                    await runtime.Wake.WaitAsync(ct);
                    continue;
                }
                var stepping = runtime.Paused && runtime.StepRequested;
                runtime.StepRequested = false;
                runtime.PlayingStep = stepping;

                RoundTrace trace;
                List<SimBlock> added, changed;
                lock (runtime.EngineLock)
                {
                    trace = runtime.Engine.PlanNextRound();
                    trace.Pace = runtime.Batch ? null : Pacer.Compute(trace, runtime.Engine.Header.LatencyMs, runtime.AutoPace);
                    (added, changed) = runtime.Engine.Context.Chain.DrainChanges();
                    runtime.Recent.Add(trace);
                    if (runtime.Recent.Count > RecentRounds) runtime.Recent.RemoveAt(0);
                }

                var round = MapRound(runtime, trace);
                simulation.Progress = runtime.VirtualCapMs > 0
                    ? Math.Min(1, runtime.Engine.Now / runtime.VirtualCapMs)
                    : Math.Min(1, (double)trace.Round / Math.Max(1, runtime.Engine.Context.Config.MaxRounds));
                simulation.TotalTransactions += added.Where(b => !b.Private).Sum(b => b.TxCount);
                simulation.UpdatedAt = DateTime.UtcNow;

                await PersistRoundAsync(runtime, round, trace, added, changed);
                OnRoundCompleted(simulation, round, trace);

                if (runtime.Batch)
                {
                    runtime.Position = trace.EndT;
                    if (trace.Round % 20 == 0) await Task.Delay(1, ct);
                    continue;
                }

                await PlayAsync(runtime, trace, ct);
                if (runtime.PlayingStep)
                {
                    runtime.PlayingStep = false;
                    PublishClock(runtime, trace.EndT, paused: true);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            _logger.LogError(ex, "Simulation {SimulationId} failed", simulation.Id);
        }
        finally
        {
            lock (runtime.Gate)
            {
                simulation.Status = failure != null
                    ? SimulationStatus.Failed
                    : ct.IsCancellationRequested ? SimulationStatus.Stopped : SimulationStatus.Completed;
                simulation.ErrorMessage = failure;
                simulation.CompletedAt = DateTime.UtcNow;
                simulation.UpdatedAt = DateTime.UtcNow;
                if (simulation.Status == SimulationStatus.Completed) simulation.Progress = 1;
                runtime.IsFinished = true;
                runtime.Paused = false;
            }
            lock (runtime.EngineLock) simulation.Results = runtime.Engine.GetMetrics();

            await PersistCompletedAsync(runtime);
            PublishClock(runtime, runtime.Position, paused: false);
            OnStatusChanged(simulation);
            _logger.LogInformation("Simulation {SimulationId} finished as {Status} after {Rounds} rounds",
                simulation.Id, simulation.Status, runtime.Engine.Round);
        }
    }

    /// <summary>
    /// Waits out the round's paced duration, re-planning the wait whenever an input
    /// (pause, speed, step, stop) wakes the loop.
    /// </summary>
    private async Task PlayAsync(Runtime runtime, RoundTrace trace, CancellationToken ct)
    {
        runtime.Position = trace.StartT;
        while (runtime.Position < trace.EndT - 1e-6 && !ct.IsCancellationRequested)
        {
            if (runtime.Batch)
            {
                runtime.Position = trace.EndT;
                break;
            }
            if (runtime.Paused && !runtime.PlayingStep)
            {
                if (runtime.StepRequested)
                {
                    runtime.StepRequested = false;
                    runtime.PlayingStep = true;
                    continue;
                }
                PublishClock(runtime, runtime.Position, paused: true, trace);
                await runtime.Wake.WaitAsync(ct);
                continue;
            }

            var rate = runtime.UserRate;
            var remaining = Pacer.WallMs(trace.Pace, runtime.Position, trace.EndT, rate);
            PublishClock(runtime, runtime.Position, paused: false, trace);
            var started = Stopwatch.GetTimestamp();
            await runtime.Wake.WaitAsync(TimeSpan.FromMilliseconds(Math.Clamp(remaining, 1, HeartbeatMs)), ct);
            var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            runtime.Position = elapsed >= remaining - 0.5
                ? trace.EndT
                : Math.Min(trace.EndT, Pacer.Advance(trace.Pace, runtime.Position, elapsed, rate));
        }
    }

    private void PublishClock(Runtime runtime, double t, bool paused, RoundTrace? trace = null)
    {
        trace ??= runtime.Recent.Count > 0 ? runtime.Recent[^1] : null;
        var paceRate = trace != null ? Pacer.RateAt(trace.Pace, t) : 1;
        runtime.Clock = new ClockState(
            trace?.Round ?? 0,
            TraceJson.R(t),
            Math.Round(paceRate * runtime.UserRate, 6),
            paused,
            runtime.UserRate,
            runtime.AutoPace,
            trace?.EndT ?? t,
            runtime.Batch);
        try
        {
            ClockChanged?.Invoke(this, new ClockChangedEventArgs(runtime.Simulation.Id, runtime.Clock));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "ClockChanged handler failed for {SimulationId}", runtime.Simulation.Id);
        }
    }

    private static ConsensusRound MapRound(Runtime runtime, RoundTrace trace)
    {
        var sim = runtime.Simulation;
        var start = sim.StartedAt ?? sim.CreatedAt;
        var nodes = runtime.Engine.Context.Nodes;
        var header = runtime.Engine.Header;
        var votes = trace.Events.Count(e => e.Kind == TraceKind.MsgSend && e.Phase != null && VotePhases.Contains(e.Phase));
        var threshold = header.Proto.TryGetValue("commitQuorum", out var q) ? Convert.ToInt32(q) : 1;
        var reason = trace.Outcome.Reason;

        return new ConsensusRound
        {
            Id = Guid.NewGuid(),
            RoundNumber = trace.Round,
            Algorithm = sim.ConsensusAlgorithm,
            Status = trace.Outcome.Success ? ConsensusRoundStatus.Completed : ConsensusRoundStatus.Failed,
            LeaderId = trace.Outcome.Leader is { } leader && leader >= 0 && leader < nodes.Count ? nodes[leader].Id : null,
            ParticipatingNodes = nodes.Count - trace.Snapshot.Down.Length,
            VotesReceived = votes,
            PositiveVotes = votes,
            ConsensusThreshold = threshold,
            StartedAt = start.AddMilliseconds(trace.StartT),
            CompletedAt = start.AddMilliseconds(trace.EndT),
            ErrorMessage = reason is { Length: > 500 } ? reason[..500] : reason,
            SimulationRunId = sim.Id,
            Data = new Dictionary<string, object>
            {
                ["messages"] = trace.Outcome.Messages,
                ["latencyMs"] = trace.Outcome.CommitLatencyMs,
                ["virtualStartMs"] = trace.StartT,
                ["virtualEndMs"] = trace.EndT,
                ["block"] = trace.Outcome.Block ?? string.Empty,
                ["blocksProduced"] = trace.Outcome.BlocksProduced,
                ["events"] = trace.Events.Count
            },
            Trace = TraceJson.Serialize(trace)
        };
    }

    private static Block MapBlock(Runtime runtime, SimBlock block)
    {
        var sim = runtime.Simulation;
        var start = sim.StartedAt ?? sim.CreatedAt;
        var nodes = runtime.Engine.Context.Nodes;
        var data = new Dictionary<string, object>
        {
            ["header"] = block.Header,
            ["round"] = block.Round,
            ["virtualMs"] = block.T
        };
        if (block.Private) data["private"] = true;
        foreach (var (key, value) in block.Meta) data[key] = value;

        return new Block
        {
            Id = Guid.NewGuid(),
            BlockNumber = block.Height,
            Hash = block.Hash,
            PreviousHash = block.Parent,
            MerkleRoot = block.MerkleRoot,
            Timestamp = start.AddMilliseconds(block.T),
            Nonce = block.Nonce,
            Difficulty = block.Difficulty,
            Size = 80 + block.TxCount * 250,
            TransactionCount = block.TxCount,
            IsValid = true,
            IsCanonical = block.Canonical && !block.Private,
            FinalizedAtMs = block.Final ? block.FinalizedT : null,
            ProposerId = block.Proposer is { } p && p >= 0 && p < nodes.Count ? nodes[p].Id : null,
            SimulationRunId = sim.Id,
            CreatedAt = DateTime.UtcNow,
            Data = data
        };
    }

    private async Task PersistCreatedAsync(Runtime runtime)
    {
        if (!_persistToDb) return;
        var simulation = runtime.Simulation;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var simRepo = scope.ServiceProvider.GetRequiredService<ISimulationRunRepository>();
            var nodeRepo = scope.ServiceProvider.GetRequiredService<INodeRepository>();

            var nodes = simulation.Nodes.ToList();
            simulation.Nodes = new List<Node>();
            try
            {
                await simRepo.AddAsync(simulation);
                foreach (var node in nodes) await nodeRepo.AddAsync(node);
            }
            finally
            {
                simulation.Nodes = nodes;
            }
            runtime.Persisted = true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Persistence of simulation {SimulationId} failed; continuing in memory", simulation.Id);
        }
    }

    private async Task PersistGenesisAsync(Runtime runtime)
    {
        if (!_persistToDb || !runtime.Persisted) return;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var blockRepo = scope.ServiceProvider.GetRequiredService<IBlockRepository>();
            await blockRepo.AddRangeAsync([MapBlock(runtime, runtime.Engine.Context.Chain.Genesis)]);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Genesis block persistence failed for {SimulationId}", runtime.Simulation.Id);
        }
    }

    private async Task PersistRoundAsync(Runtime runtime, ConsensusRound round, RoundTrace trace,
        List<SimBlock> added, List<SimBlock> changed)
    {
        if (!_persistToDb || !runtime.Persisted) return;
        var simulation = runtime.Simulation;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var roundRepo = scope.ServiceProvider.GetRequiredService<IConsensusRoundRepository>();
            var blockRepo = scope.ServiceProvider.GetRequiredService<IBlockRepository>();
            var eventRepo = scope.ServiceProvider.GetRequiredService<IEventLogRepository>();

            var runs = scope.ServiceProvider.GetRequiredService<ISimulationRunRepository>();
            await runs.ExecuteAtomicallyAsync(async () =>
            {
                await roundRepo.AddAsync(round);
                if (added.Count > 0) await blockRepo.AddRangeAsync(added.Select(b => MapBlock(runtime, b)).ToList());
                if (changed.Count > 0)
                {
                    await blockRepo.UpdateChainFlagsAsync(simulation.Id, changed
                        .Select(b => new BlockChainFlags(b.Hash, b.Canonical && !b.Private, b.Final ? b.FinalizedT : null))
                        .ToList());
                }

                var summary = EventLog.Info(simulation.Id, "RoundCompleted",
                    $"Round {trace.Round} {(trace.Outcome.Success ? "succeeded" : "failed")}" +
                    (trace.Outcome.Reason != null ? $": {trace.Outcome.Reason}" : string.Empty),
                    new Dictionary<string, object>
                    {
                        ["messages"] = trace.Outcome.Messages,
                        ["latencyMs"] = trace.Outcome.CommitLatencyMs,
                        ["block"] = trace.Outcome.Block ?? string.Empty
                    });
                summary.ConsensusRoundId = round.Id;
                summary.Source = nameof(SimulationService);
                await eventRepo.AddAsync(summary);

                foreach (var e in trace.Events.Where(e => LoggedKinds.Contains(e.Kind)).Take(20))
                {
                    var data = e.Data != null ? new Dictionary<string, object>(e.Data) : new Dictionary<string, object>();
                    data["t"] = e.T;
                    if (e.Node.HasValue) data["node"] = e.Node.Value;
                    var message = $"{e.Kind} at {e.T / 1000:F2}s" + (e.Node.HasValue ? $" by Node_{e.Node + 1}" : string.Empty);
                    var log = e.Kind is TraceKind.SafetyViolation or TraceKind.Slash or TraceKind.Flagged
                        ? EventLog.Warning(simulation.Id, e.Kind.ToString(), message, data)
                        : EventLog.Info(simulation.Id, e.Kind.ToString(), message, data);
                    log.ConsensusRoundId = round.Id;
                    log.Source = nameof(SimulationService);
                    await eventRepo.AddAsync(log);
                }
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Persistence of round {Round} for simulation {SimulationId} failed", trace.Round, simulation.Id);
        }
    }

    private async Task PersistStatusAsync(Runtime runtime)
    {
        if (!_persistToDb || !runtime.Persisted) return;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var simRepo = scope.ServiceProvider.GetRequiredService<ISimulationRunRepository>();
            var stored = await simRepo.GetByIdAsync(runtime.Simulation.Id);
            if (stored == null) return;
            stored.Status = runtime.Simulation.Status;
            stored.StartedAt = runtime.Simulation.StartedAt;
            stored.UpdatedAt = DateTime.UtcNow;
            await simRepo.UpdateAsync(stored);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Status persistence for simulation {SimulationId} failed", runtime.Simulation.Id);
        }
    }

    private async Task PersistCompletedAsync(Runtime runtime)
    {
        if (!_persistToDb || !runtime.Persisted) return;
        var simulation = runtime.Simulation;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var simRepo = scope.ServiceProvider.GetRequiredService<ISimulationRunRepository>();
            var stored = await simRepo.GetByIdAsync(simulation.Id);
            if (stored == null) return;
            stored.Status = simulation.Status;
            stored.StartedAt = simulation.StartedAt;
            stored.CompletedAt = simulation.CompletedAt;
            stored.Progress = simulation.Progress;
            stored.TotalTransactions = simulation.TotalTransactions;
            stored.ErrorMessage = simulation.ErrorMessage;
            stored.Results = simulation.Results;
            stored.UpdatedAt = DateTime.UtcNow;
            await simRepo.UpdateAsync(stored);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Final persistence for simulation {SimulationId} failed", simulation.Id);
        }
    }

    private Runtime? Find(Guid simulationId)
    {
        lock (_lock) return _runs.TryGetValue(simulationId, out var runtime) ? runtime : null;
    }

    private void TrimFinishedRuns()
    {
        var finished = _runs.Values.Where(r => r.IsFinished)
            .OrderByDescending(r => r.Simulation.CompletedAt ?? r.Simulation.CreatedAt)
            .Skip(RetainedFinishedRuns)
            .Select(r => r.Simulation.Id)
            .ToList();
        foreach (var id in finished) _runs.Remove(id);
    }

    private void OnStatusChanged(SimulationRun simulation)
    {
        try
        {
            SimulationStatusChanged?.Invoke(this, new SimulationStatusChangedEventArgs(simulation));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SimulationStatusChanged handler failed for {SimulationId}", simulation.Id);
        }
    }

    private void OnRoundCompleted(SimulationRun simulation, ConsensusRound round, RoundTrace trace)
    {
        try
        {
            RoundCompleted?.Invoke(this, new RoundCompletedEventArgs(simulation, round, trace));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "RoundCompleted handler failed for {SimulationId} round {Round}", simulation.Id, trace.Round);
        }
    }

    private sealed class Runtime
    {
        public Runtime(SimulationRun simulation, SimulationEngine engine)
        {
            Simulation = simulation;
            Engine = engine;
            Clock = new ClockState(0, 0, 1, false, 1, true, 0, false);
        }

        public SimulationRun Simulation { get; }
        public SimulationEngine Engine { get; }
        public object Gate { get; } = new();
        public object EngineLock { get; } = new();
        public CancellationTokenSource Cancellation { get; } = new();
        public SemaphoreSlim Wake { get; } = new(0, int.MaxValue);
        public List<RoundTrace> Recent { get; } = new();
        public Task? Loop { get; set; }
        public bool Persisted { get; set; }
        public bool IsFinished { get; set; }
        public volatile bool Paused;
        public volatile bool StepRequested;
        public volatile bool PlayingStep;
        public volatile bool AutoPace = true;
        public volatile bool Batch;
        public double UserRate { get; set; } = 1;
        public double Position { get; set; }
        public double VirtualCapMs { get; init; }
        public ClockState Clock { get; set; }
    }
}
