using Consensus.Core.Analytics;
using Consensus.Core.Interfaces;
using Consensus.Core.Simulation.Chain;
using Consensus.Core.Simulation.Network;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Simulation.Engine;

/// <summary>
/// Deterministic round planner. Given the same config and the same sequence of
/// operator inputs (faults, policy changes) applied at the same rounds, it produces
/// byte-identical traces. It has no clock of its own; playback is the caller's job.
/// </summary>
public sealed class SimulationEngine
{
    private readonly IConsensusProtocol _protocol;
    private readonly EngineContext _ctx;
    private readonly List<FaultCommand> _scheduled;
    private readonly List<(double AtMs, FaultCommand Command)> _recoveries = new();
    private readonly Queue<FaultCommand> _liveFaults = new();
    private readonly Queue<(string Key, double Value)> _policyChanges = new();
    private readonly object _inputLock = new();
    private long _nextSeq;

    public SimulationEngine(EngineConfig config, IConsensusProtocol protocol, IReadOnlyList<Guid>? nodeIds = null)
    {
        if (config.NodeCount < protocol.MinimumNodes)
            throw new ArgumentException($"{protocol.ShortName} needs at least {protocol.MinimumNodes} nodes");

        _protocol = protocol;
        var rng = new Random(config.Seed);
        var nodes = CreateNodes(config, protocol, rng);
        if (nodeIds != null)
            for (var i = 0; i < nodes.Count && i < nodeIds.Count; i++) nodes[i].Id = nodeIds[i];
        var network = NetworkModel.Create(config.NodeCount, config.Topology, config.LatencyMs, config.Jitter, config.Seed);
        var chain = new ChainState(config.NodeCount, config.Seed, protocol.ShortName);
        _ctx = new EngineContext(config, nodes, network, chain, rng) { ProbabilisticFinality = protocol.ProbabilisticFinality };
        _ctx.Policies = new PolicySet(protocol.PolicyDefaults(_ctx), config.Policies);
        protocol.Initialize(_ctx);
        _scheduled = config.FaultSchedule.ToList();
        Header = BuildHeader();
    }

    public TraceHeader Header { get; }
    public EngineContext Context => _ctx;
    public IConsensusProtocol Protocol => _protocol;
    public long Round => _ctx.Round;
    public double Now => _ctx.Now;
    public bool Finished => _ctx.Round >= _ctx.Config.MaxRounds;

    public void EnqueueFault(FaultCommand command)
    {
        lock (_inputLock) _liveFaults.Enqueue(command);
    }

    public bool EnqueuePolicy(string key, double value)
    {
        if (!double.IsFinite(value) || !_ctx.Policies.Contains(key)) return false;
        lock (_inputLock) _policyChanges.Enqueue((key, value));
        return true;
    }

    public List<PolicyDescriptor> DescribePolicies() => _ctx.Policies.Describe();

    public RoundTrace PlanNextRound()
    {
        var ctx = _ctx;
        ctx.Round++;
        var t0 = ctx.Now;
        ctx.RoundStartT = t0;
        var events = new List<TraceEvent>();
        ctx.Trace.Begin(events);
        ctx.Outcome = new RoundOutcome();
        ctx.RoundEnd = t0;

        var snapshot = BuildSnapshot();
        ctx.Trace.Emit(TraceKind.RoundStart, t0, data: new Dictionary<string, object> { ["round"] = ctx.Round });
        ApplyInputs(t0);

        _protocol.PlanRound(ctx);

        var last = t0;
        foreach (var e in events)
        {
            last = Math.Max(last, e.T);
            if (e.Arrive.HasValue) last = Math.Max(last, e.Arrive.Value);
        }
        var end = Math.Max(ctx.RoundEnd, last);
        if (end <= t0) end = t0 + 1;
        end = TraceJson.R(end);

        ctx.Trace.Emit(TraceKind.RoundEnd, end, ctx.Outcome.Leader, block: ctx.Outcome.Block,
            data: new Dictionary<string, object> { ["ok"] = ctx.Outcome.Success, ["msgs"] = ctx.Outcome.Messages });
        _nextSeq = ctx.Trace.Close(_nextSeq);

        ctx.Metrics.Rounds++;
        if (ctx.Outcome.Success)
        {
            ctx.Metrics.SuccessfulRounds++;
            if (ctx.Outcome.CommitLatencyMs > 0) ctx.Metrics.CommitLatencies.Add(ctx.Outcome.CommitLatencyMs);
        }
        ctx.Metrics.BlocksProduced += ctx.Outcome.BlocksProduced;
        if (string.Equals(ctx.Config.PayloadMode, "FederatedLearning", StringComparison.OrdinalIgnoreCase)
            && ctx.Outcome.Success && ctx.Outcome.BlocksProduced > 0)
        {
            ctx.Metrics.FlRounds++;
            ctx.Metrics.FlRoundMsSum += end - t0;
            ctx.Metrics.FlParticipants = ctx.Config.FlParticipants;
        }
        ctx.Now = end;

        return new RoundTrace
        {
            Round = ctx.Round,
            StartT = t0,
            EndT = end,
            Snapshot = snapshot,
            Events = events,
            Outcome = ctx.Outcome
        };
    }

    public Dictionary<string, object> GetMetrics()
    {
        var ctx = _ctx;
        var m = ctx.Metrics;
        var chain = ctx.Chain;
        var canonical = chain.PathToGenesis(chain.Head.Hash).Where(b => b.Height > 0).ToList();
        var produced = chain.All.Count(b => b.Height > 0 && !b.Private);
        var orphans = chain.All.Count(b => b.Orphan);
        var seconds = Math.Max(ctx.Now / 1000.0, 1e-9);
        var tx = canonical.Sum(b => b.TxCount);
        var perNode = new int[ctx.N];
        foreach (var b in canonical)
            if (b.Proposer is { } p && p >= 0 && p < ctx.N) perNode[p]++;
        var finalityLags = canonical
            .Where(b => b.Final && b.FinalizedT.HasValue)
            .Select(b => b.FinalizedT!.Value - b.T)
            .ToList();

        var result = new Dictionary<string, object>
        {
            ["rounds"] = m.Rounds,
            ["successfulRounds"] = m.SuccessfulRounds,
            ["successRate"] = m.Rounds > 0 ? Math.Round((double)m.SuccessfulRounds / m.Rounds, 4) : 0,
            ["blocks"] = canonical.Count,
            ["blocksProduced"] = produced,
            ["orphans"] = orphans,
            ["orphanRate"] = produced > 0 ? Math.Round((double)orphans / produced, 4) : 0,
            ["reorgs"] = m.Reorgs,
            ["maxReorgDepth"] = m.ReorgDepths.Count > 0 ? m.ReorgDepths.Max() : 0,
            ["messages"] = m.Messages,
            ["messagesPerBlock"] = canonical.Count > 0 ? Math.Round((double)m.Messages / canonical.Count, 2) : m.Messages,
            ["transactions"] = tx,
            ["throughputTps"] = Math.Round(tx / seconds, 3),
            ["avgBlockTimeMs"] = canonical.Count > 0 ? Math.Round(ctx.Now / canonical.Count, 1) : 0,
            ["commitLatencyP50"] = Math.Round(FairnessMetrics.Percentile(m.CommitLatencies, 50), 1),
            ["commitLatencyP95"] = Math.Round(FairnessMetrics.Percentile(m.CommitLatencies, 95), 1),
            ["commitLatencyP99"] = Math.Round(FairnessMetrics.Percentile(m.CommitLatencies, 99), 1),
            ["finalityLagP50"] = Math.Round(FairnessMetrics.Percentile(finalityLags, 50), 1),
            ["finalityLagP95"] = Math.Round(FairnessMetrics.Percentile(finalityLags, 95), 1),
            ["finalizedHeight"] = chain.LastFinal()?.Height ?? 0,
            ["viewChanges"] = m.ViewChanges,
            ["slotsMissed"] = m.SlotsMissed,
            ["slashes"] = m.Slashes,
            ["equivocations"] = m.Equivocations,
            ["safetyViolations"] = m.SafetyViolations,
            ["settledReverted"] = m.SettledReverted,
            ["elections"] = m.Elections,
            ["faultsApplied"] = m.FaultsApplied,
            ["privateReleases"] = m.PrivateReleases,
            ["workHashes"] = Math.Round(m.WorkHashes),
            ["leaderGini"] = Math.Round(FairnessMetrics.ComputeGini(perNode), 4),
            ["leaderEntropy"] = Math.Round(FairnessMetrics.ComputeShannonEntropy(perNode), 4),
            ["leaderEntropyMax"] = Math.Round(Math.Log2(Math.Max(ctx.N, 1)), 4),
            ["virtualSeconds"] = Math.Round(seconds, 3)
        };
        if (m.CheaterFlaggedRound.HasValue) result["cheaterFlaggedRound"] = m.CheaterFlaggedRound.Value;
        if (m.FaultyWitnessRemovedRound.HasValue) result["faultyWitnessRemovedRound"] = m.FaultyWitnessRemovedRound.Value;
        if (m.FlRounds > 0)
        {
            result["flRounds"] = m.FlRounds;
            result["flParticipants"] = m.FlParticipants;
            result["flRoundMs"] = Math.Round(m.FlRoundMsSum / m.FlRounds, 1);
        }

        foreach (var (key, value) in _protocol.GetMetrics(ctx)) result[key] = value;
        return result;
    }

    private static List<SimNode> CreateNodes(EngineConfig config, IConsensusProtocol protocol, Random rng)
    {
        var n = config.NodeCount;
        var nodes = new List<SimNode>(n);
        for (var i = 0; i < n; i++)
        {
            var stake = rng.Next(100, 601);
            nodes.Add(new SimNode
            {
                Index = i,
                Id = Guid.Empty,
                Name = $"Node_{i + 1}",
                Power = rng.Next(50, 151),
                Stake = stake,
                InitialStake = stake
            });
        }

        var byzantine = config.ByzantineNodes?.Where(i => i >= 0 && i < n).Distinct().ToArray()
                        ?? SampleIndices(n, Math.Clamp(config.ByzantineCount, 0, n - 1), rng);
        var behavior = config.ByzantineBehavior is { } b && protocol.ByzantineBehaviors.Contains(b)
            ? b
            : protocol.DefaultByzantineBehavior;
        foreach (var i in byzantine)
        {
            nodes[i].Byzantine = true;
            nodes[i].Behavior = behavior;
        }

        if (config.AttackerShare is { } share && byzantine.Length > 0 && share is > 0 and < 1)
        {
            var honestPower = nodes.Where(x => !x.Byzantine).Sum(x => x.Power);
            var targetTotal = honestPower * share / (1 - share);
            var each = targetTotal / byzantine.Length;
            foreach (var i in byzantine) nodes[i].Power = Math.Round(each, 2);
        }
        return nodes;
    }

    private static int[] SampleIndices(int n, int k, Random rng)
    {
        var pool = Enumerable.Range(0, n).ToArray();
        for (var i = 0; i < k; i++)
        {
            var j = i + rng.Next(n - i);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }
        return pool.Take(k).OrderBy(x => x).ToArray();
    }

    private TraceHeader BuildHeader()
    {
        var ctx = _ctx;
        return new TraceHeader
        {
            Protocol = _protocol.ShortName,
            Algorithm = _protocol.Algorithm.ToString(),
            Seed = ctx.Config.Seed,
            Topology = ctx.Config.Topology.ToString(),
            LatencyMs = ctx.Network.BaseLatencyMs,
            BlockTimeMs = ctx.Config.BlockTimeMs,
            LabMode = ctx.Config.LabMode,
            Nodes = ctx.Nodes.Select(node =>
            {
                var (x, y) = ctx.Network.Position(node.Index);
                return new HeaderNode
                {
                    I = node.Index,
                    Id = node.Id.ToString(),
                    Name = node.Name,
                    X = x,
                    Y = y,
                    Power = node.Power,
                    Stake = node.Stake,
                    Byz = node.Byzantine,
                    Behavior = node.Byzantine ? node.Behavior : "honest"
                };
            }).ToList(),
            Links = ctx.Network.Links.Select(l => new[] { (double)l.A, l.B, l.LatencyMs }).ToList(),
            Policies = ctx.Policies.Describe(),
            Proto = new Dictionary<string, object>(_protocol.HeaderInfo(ctx))
            {
                ["finality"] = _protocol.ProbabilisticFinality ? "probabilistic" : "deterministic",
                ["behaviors"] = _protocol.ByzantineBehaviors.ToArray()
            }
        };
    }

    private RoundSnapshot BuildSnapshot()
    {
        var ctx = _ctx;
        var proto = _protocol.Snapshot(ctx);
        proto["pol"] = ctx.Policies.Describe().ToDictionary(p => p.Key, p => (object)p.Value);
        proto["stake"] = ctx.Nodes.Select(n => Math.Round(n.Stake, 2)).ToArray();
        if (ctx.Nodes.Any(n => n.Behavior != Header.Nodes[n.Index].Behavior))
            proto["behaviors"] = ctx.Nodes.Select(n => n.Behavior).ToArray();
        if (Math.Abs(ctx.Network.LatencyScale - 1) > 1e-9) proto["latencyScale"] = ctx.Network.LatencyScale;
        return new RoundSnapshot
        {
            Down = ctx.Nodes.Where(n => n.Down).Select(n => n.Index).ToArray(),
            Byzantine = ctx.Nodes.Where(n => n.Byzantine).Select(n => n.Index).ToArray(),
            Partition = ctx.Network.Partition,
            Heads = ctx.Chain.LocalHeadIds(),
            Chain = ctx.Chain.Recent(12),
            Proto = proto
        };
    }

    private void ApplyInputs(double t)
    {
        var ctx = _ctx;

        foreach (var (atMs, command) in _recoveries.Where(r => r.AtMs <= t).ToList())
        {
            _recoveries.Remove((atMs, command));
            ApplyFault(command, t, scheduled: true);
        }

        foreach (var command in _scheduled.ToList())
        {
            var due = (command.AtRound.HasValue && command.AtRound.Value <= ctx.Round)
                      || (command.TriggerAtSeconds.HasValue && command.TriggerAtSeconds.Value * 1000 <= t);
            if (!due) continue;
            _scheduled.Remove(command);
            ApplyFault(command, t, scheduled: true);
        }

        List<FaultCommand> live;
        List<(string Key, double Value)> policies;
        lock (_inputLock)
        {
            live = _liveFaults.ToList();
            _liveFaults.Clear();
            policies = _policyChanges.ToList();
            _policyChanges.Clear();
        }

        foreach (var command in live) ApplyFault(command, t, scheduled: false);

        foreach (var (key, value) in policies)
        {
            var before = ctx.Policies[key];
            if (!ctx.Policies.TrySet(key, value, out var applied) || Math.Abs(applied - before) < 1e-12) continue;
            ctx.Trace.Emit(TraceKind.PolicyChanged, t, data: new Dictionary<string, object>
            {
                ["key"] = key,
                ["from"] = before,
                ["to"] = applied
            });
        }
    }

    private void ApplyFault(FaultCommand command, double t, bool scheduled)
    {
        var ctx = _ctx;
        var n = ctx.N;
        var targets = ResolveTargets(command);
        var data = new Dictionary<string, object> { ["type"] = command.Type, ["nodes"] = targets };
        if (scheduled) data["scheduled"] = true;

        switch (command.Type)
        {
            case FaultTypes.Crash:
                CancelNodeRecoveries(FaultTypes.Recover, targets);
                foreach (var i in targets)
                {
                    ctx.Nodes[i].Down = true;
                    ctx.Network.SetDown(i, true);
                }
                Emit(TraceKind.FaultApplied);
                ScheduleRecovery(command with { Type = FaultTypes.Recover, Nodes = targets });
                break;
            case FaultTypes.Recover:
                var recovering = command.Nodes == null && command.Target == null
                    ? ctx.Nodes.Where(x => x.Down).Select(x => x.Index).ToArray()
                    : targets;
                CancelNodeRecoveries(FaultTypes.Recover, recovering);
                foreach (var i in recovering)
                {
                    ctx.Nodes[i].Down = false;
                    ctx.Network.SetDown(i, false);
                }
                data["nodes"] = recovering;
                ctx.Trace.Emit(TraceKind.FaultCleared, t, data: data);
                break;
            case FaultTypes.Partition:
                _recoveries.RemoveAll(r => r.Command.Type == FaultTypes.Heal);
                var groupA = targets.Length > 0 && targets.Length < n
                    ? targets
                    : Enumerable.Range(0, Math.Max(1, n / 2)).ToArray();
                var setA = groupA.ToHashSet();
                var groups = new[] { groupA, Enumerable.Range(0, n).Where(i => !setA.Contains(i)).ToArray() };
                ctx.Network.SetPartition(groups);
                data["nodes"] = groupA;
                data["groups"] = groups;
                Emit(TraceKind.FaultApplied);
                ScheduleRecovery(command with { Type = FaultTypes.Heal });
                break;
            case FaultTypes.Heal:
                _recoveries.RemoveAll(r => r.Command.Type == FaultTypes.Heal);
                ctx.Network.SetPartition(null);
                ctx.Trace.Emit(TraceKind.FaultCleared, t, data: data);
                break;
            case FaultTypes.Latency:
                _recoveries.RemoveAll(r => r.Command.Type == FaultTypes.Latency);
                var scale = command.LatencyScale ?? 3;
                ctx.Network.SetLatencyScale(scale);
                data["scale"] = ctx.Network.LatencyScale;
                if (Math.Abs(scale - 1) < 1e-9) ctx.Trace.Emit(TraceKind.FaultCleared, t, data: data);
                else
                {
                    Emit(TraceKind.FaultApplied);
                    ScheduleRecovery(command with { Type = FaultTypes.Latency, LatencyScale = 1 });
                }
                break;
            case FaultTypes.Byzantine:
                CancelNodeRecoveries(FaultTypes.Honest, targets);
                var behavior = command.Behavior is { } b && _protocol.ByzantineBehaviors.Contains(b)
                    ? b
                    : _protocol.DefaultByzantineBehavior;
                foreach (var i in targets)
                {
                    ctx.Nodes[i].Byzantine = true;
                    ctx.Nodes[i].Behavior = behavior;
                }
                data["behavior"] = behavior;
                Emit(TraceKind.FaultApplied);
                ScheduleRecovery(command with { Type = FaultTypes.Honest, Nodes = targets });
                break;
            case FaultTypes.Honest:
                CancelNodeRecoveries(FaultTypes.Honest, targets);
                foreach (var i in targets)
                {
                    ctx.Nodes[i].Byzantine = false;
                    ctx.Nodes[i].Behavior = "honest";
                }
                ctx.Trace.Emit(TraceKind.FaultCleared, t, data: data);
                break;
            case FaultTypes.ClearAll:
                foreach (var node in ctx.Nodes)
                {
                    node.Down = false;
                    node.Byzantine = false;
                    node.Behavior = "honest";
                    ctx.Network.SetDown(node.Index, false);
                }
                ctx.Network.SetPartition(null);
                ctx.Network.SetLatencyScale(1);
                _recoveries.Clear();
                ctx.Trace.Emit(TraceKind.FaultCleared, t, data: data);
                break;
        }
        return;

        void Emit(TraceKind kind)
        {
            ctx.Metrics.FaultsApplied++;
            ctx.Trace.Emit(kind, t, targets.Length == 1 ? targets[0] : null, data: data);
        }

        void ScheduleRecovery(FaultCommand inverse)
        {
            if (command.DurationSeconds is not { } seconds || seconds <= 0) return;
            if (string.Equals(command.Recovery, "manual", StringComparison.OrdinalIgnoreCase)) return;
            _recoveries.Add((t + seconds * 1000, inverse with { DurationSeconds = null, AtRound = null, TriggerAtSeconds = null }));
        }
    }

    private void CancelNodeRecoveries(string type, int[] targets)
    {
        // A new intervention replaces the previous timer only for its own nodes.
        for (var i = _recoveries.Count - 1; i >= 0; i--)
        {
            var recovery = _recoveries[i];
            if (recovery.Command.Type != type || recovery.Command.Nodes == null) continue;
            var remaining = recovery.Command.Nodes.Except(targets).ToArray();
            if (remaining.Length == 0) _recoveries.RemoveAt(i);
            else _recoveries[i] = (recovery.AtMs, recovery.Command with { Nodes = remaining });
        }
    }

    private int[] ResolveTargets(FaultCommand command)
    {
        var ctx = _ctx;
        var n = ctx.N;
        if (command.Nodes is { Length: > 0 } explicitNodes)
            return explicitNodes.Where(i => i >= 0 && i < n).Distinct().OrderBy(i => i).ToArray();

        if (string.Equals(command.Target, "leader", StringComparison.OrdinalIgnoreCase)
            && _protocol.CurrentLeader(ctx) is { } leader)
            return [leader];

        if (command.AffectedNodeFraction is { } fraction && fraction > 0)
        {
            var count = Math.Clamp((int)Math.Ceiling(fraction * n), 1, n - 1);
            return command.Type == FaultTypes.Partition
                ? Enumerable.Range(0, count).ToArray()
                : Enumerable.Range(n - count, count).ToArray();
        }

        return command.Type switch
        {
            FaultTypes.Crash or FaultTypes.Byzantine => [_protocol.CurrentLeader(ctx) ?? 0],
            FaultTypes.Honest => ctx.Nodes.Where(x => x.Byzantine).Select(x => x.Index).ToArray(),
            _ => []
        };
    }
}
