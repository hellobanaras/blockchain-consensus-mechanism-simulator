using Microsoft.AspNetCore.SignalR;
using Consensus.Core.Entities;
using Consensus.Core.Enums;
using Consensus.Core.Interfaces;
using Consensus.Core.Models;
using Consensus.Core.Simulation.Trace;
using Consensus.Web.Hubs;
using Consensus.Web.Models;

namespace Consensus.Web.Services;

/// <summary>
/// Relays the in-process simulation runtime to SignalR clients outside Blazor: each round's
/// trace when it starts playing, the playback clock, status changes, and a once-a-second
/// summary for dashboards. Blazor pages subscribe to <see cref="ISimulationService"/> directly.
/// </summary>
public class SimulationHostedService : BackgroundService
{
    private readonly ILogger<SimulationHostedService> _logger;
    private readonly ISimulationService _simulations;
    private readonly IHubContext<SimulationHub> _hubContext;

    public SimulationHostedService(
        ILogger<SimulationHostedService> logger,
        ISimulationService simulations,
        IHubContext<SimulationHub> hubContext)
    {
        _logger = logger;
        _simulations = simulations;
        _hubContext = hubContext;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _simulations.SimulationStatusChanged += OnSimulationStatusChanged;
        _simulations.RoundCompleted += OnRoundCompleted;
        _simulations.ClockChanged += OnClockChanged;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await BroadcastSummariesAsync();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error broadcasting simulation summaries");
                }
                await Task.Delay(1000, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _simulations.SimulationStatusChanged -= OnSimulationStatusChanged;
            _simulations.RoundCompleted -= OnRoundCompleted;
            _simulations.ClockChanged -= OnClockChanged;
        }
    }

    private async Task BroadcastSummariesAsync()
    {
        var simulations = await _simulations.GetSimulationsAsync();
        foreach (var simulation in simulations.Where(s => s.Status is SimulationStatus.Running or SimulationStatus.Paused))
        {
            var update = await BuildUpdateAsync(_simulations, simulation);
            await _hubContext.Clients.Group(SimulationHub.GroupName(simulation.Id)).SendAsync("SimulationUpdate", update);
            await _hubContext.Clients.Group("dashboard").SendAsync("SimulationListUpdate", update);
        }
    }

    public static async Task<SimulationUpdate> BuildUpdateAsync(ISimulationService service, SimulationRun simulation)
    {
        var metrics = await service.GetSimulationMetricsAsync(simulation.Id);
        var engine = metrics?.Engine ?? new Dictionary<string, object>();
        var elapsed = simulation.StartedAt.HasValue
            ? (simulation.CompletedAt ?? DateTime.UtcNow) - simulation.StartedAt.Value
            : TimeSpan.Zero;
        TimeSpan? remaining = simulation.Status == SimulationStatus.Running && simulation.Progress > 0.01
            ? TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - simulation.Progress) / simulation.Progress)
            : null;

        return new SimulationUpdate
        {
            SimulationId = simulation.Id,
            Name = simulation.Name,
            Status = simulation.Status,
            Algorithm = simulation.ConsensusAlgorithm,
            TotalRounds = metrics?.ConsensusRounds ?? 0,
            BlocksCreated = metrics?.TotalBlocks ?? 0,
            TransactionsProcessed = simulation.TotalTransactions,
            RunningDuration = elapsed,
            EstimatedTimeRemaining = remaining,
            ProgressPercentage = Math.Round(simulation.Progress * 100, 1),
            Metrics = new Models.SimulationMetrics
            {
                AverageRoundTime = Read(engine, "virtualSeconds") * 1000 / Math.Max(1, metrics?.ConsensusRounds ?? 1),
                AverageBlockTime = metrics?.AverageBlockTime ?? 0,
                TransactionThroughput = metrics?.ThroughputTps ?? 0,
                ConsensusSuccessRate = Read(engine, "successRate"),
                NetworkUtilization = 0,
                TotalByzantineFaults = simulation.ByzantineNodeCount,
                FaultTolerance = metrics?.FaultTolerance ?? 0,
                EnergyEfficiency = 0
            },
            ActiveNodes = metrics?.ActiveNodes ?? simulation.NodeCount,
            FailedNodes = simulation.NodeCount - (metrics?.ActiveNodes ?? simulation.NodeCount),
            LastUpdated = DateTime.UtcNow
        };
    }

    private static double Read(Dictionary<string, object> metrics, string key) =>
        metrics.TryGetValue(key, out var value) ? Consensus.Core.Simulation.Engine.EngineConfig.AsDouble(value) ?? 0 : 0;

    private RoundUpdate CreateRoundUpdate(SimulationRun simulation, ConsensusRound round, RoundTrace trace)
    {
        var leader = round.LeaderId.HasValue ? simulation.Nodes.FirstOrDefault(n => n.Id == round.LeaderId.Value) : null;
        var events = new List<RoundEvent>
        {
            new()
            {
                Timestamp = round.CompletedAt ?? DateTime.UtcNow,
                EventType = round.Status == ConsensusRoundStatus.Completed ? "RoundCompleted" : "RoundFailed",
                NodeId = round.LeaderId,
                Message = trace.Outcome.Success
                    ? $"Round {round.RoundNumber}: {leader?.Name ?? "a node"} produced block {trace.Outcome.Block}"
                    : $"Round {round.RoundNumber} failed: {trace.Outcome.Reason}",
                Severity = trace.Outcome.Success ? "Info" : "Warning"
            }
        };

        return new RoundUpdate
        {
            SimulationId = simulation.Id,
            RoundNumber = round.RoundNumber,
            RoundStatus = round.Status,
            LeaderId = round.LeaderId,
            LeaderName = leader?.Name,
            ParticipatingNodes = round.ParticipatingNodes,
            VotesReceived = round.VotesReceived,
            PositiveVotes = round.PositiveVotes,
            ConsensusPercentage = round.GetConsensusPercentage(),
            RoundDuration = TimeSpan.FromMilliseconds(trace.EndT - trace.StartT),
            RoundStartTime = round.StartedAt,
            ProposedValue = trace.Outcome.Block,
            Events = events,
            Metrics = new Models.RoundMetrics
            {
                AverageResponseTime = trace.Outcome.CommitLatencyMs,
                NetworkThroughput = 0,
                MessageCount = trace.Outcome.Messages,
                NetworkLatency = simulation.NetworkLatencyMs,
                ConsensusEfficiency = trace.Outcome.Success ? 1.0 : 0.0
            },
            IsCompleted = true,
            ErrorMessage = trace.Outcome.Success ? null : trace.Outcome.Reason
        };
    }

    private async void OnSimulationStatusChanged(object? sender, SimulationStatusChangedEventArgs e)
    {
        try
        {
            var statusUpdate = new
            {
                SimulationId = e.Simulation.Id,
                Name = e.Simulation.Name,
                Status = e.Simulation.Status,
                Timestamp = DateTime.UtcNow,
                Message = $"Simulation status changed to {e.Simulation.Status}"
            };
            await _hubContext.Clients.Group(SimulationHub.GroupName(e.Simulation.Id)).SendAsync("SimulationStatusChanged", statusUpdate);
            await _hubContext.Clients.Group("dashboard").SendAsync("SimulationStatusChanged", statusUpdate);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error relaying status change for {SimulationId}", e.Simulation.Id);
        }
    }

    private async void OnRoundCompleted(object? sender, RoundCompletedEventArgs e)
    {
        try
        {
            var group = _hubContext.Clients.Group(SimulationHub.GroupName(e.Simulation.Id));
            await group.SendAsync("RoundTrace", e.Simulation.Id, TraceJson.Serialize(e.Trace));
            await group.SendAsync("RoundCompleted", CreateRoundUpdate(e.Simulation, e.Round, e.Trace));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error relaying round {Round} for {SimulationId}", e.Round.RoundNumber, e.Simulation.Id);
        }
    }

    private async void OnClockChanged(object? sender, ClockChangedEventArgs e)
    {
        try
        {
            await _hubContext.Clients.Group(SimulationHub.GroupName(e.SimulationId)).SendAsync("Clock", e.SimulationId, e.Clock);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error relaying clock for {SimulationId}", e.SimulationId);
        }
    }
}
