using Microsoft.AspNetCore.SignalR;
using Consensus.Core.Interfaces;
using Consensus.Core.Models;
using Consensus.Web.Models;
using Consensus.Core.Enums;

namespace Consensus.Web.Hubs;

/// <summary>
/// SignalR hub for real-time simulation updates
/// </summary>
public class SimulationHub : Hub
{
    private readonly ISimulationService _simulationService;
    private readonly ILogger<SimulationHub> _logger;

    public SimulationHub(ISimulationService simulationService, ILogger<SimulationHub> logger)
    {
        _simulationService = simulationService;
        _logger = logger;
    }

    /// <summary>
    /// Joins a simulation group to receive updates for a specific simulation
    /// </summary>
    /// <param name="simulationId">ID of the simulation to monitor</param>
    public async Task JoinSimulation(string simulationId)
    {
        try
        {
            if (!Guid.TryParse(simulationId, out var id))
            {
                await Clients.Caller.SendAsync("Error", "Invalid simulation ID format");
                return;
            }

            // Join first: a watcher may connect before the run is live in this process.
            await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(id));

            var simulation = await _simulationService.GetSimulationAsync(id);
            if (simulation == null)
            {
                await Clients.Caller.SendAsync("Error", $"Simulation {simulationId} is not running on this server");
                return;
            }

            _logger.LogDebug("Client {ConnectionId} joined simulation {SimulationId}", 
                Context.ConnectionId, simulationId);

            var currentState = await Services.SimulationHostedService.BuildUpdateAsync(_simulationService, simulation);
            await Clients.Caller.SendAsync("SimulationUpdate", currentState);

            await Clients.Caller.SendAsync("JoinedSimulation", new
            {
                SimulationId = simulationId,
                Message = $"Successfully joined simulation {simulation.Name}",
                Status = simulation.Status.ToString()
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error joining simulation {SimulationId} for connection {ConnectionId}", 
                simulationId, Context.ConnectionId);
            await Clients.Caller.SendAsync("Error", "Failed to join simulation");
        }
    }

    /// <summary>
    /// The run's trace header, recent rounds and playback clock as compact trace JSON, so a
    /// client that joins mid-run can render at once. Null when the run is not live here.
    /// </summary>
    public string? GetTheatre(string simulationId, int maxRounds = 30)
    {
        if (!Guid.TryParse(simulationId, out var id)) return null;
        var snapshot = _simulationService.GetTheatreSnapshot(id, Math.Clamp(maxRounds, 1, 60));
        return snapshot == null ? null : Core.Simulation.Trace.TraceJson.Serialize(snapshot);
    }

    /// <summary>
    /// Leaves a simulation group to stop receiving updates
    /// </summary>
    /// <param name="simulationId">ID of the simulation to stop monitoring</param>
    public async Task LeaveSimulation(string simulationId)
    {
        try
        {
            if (!Guid.TryParse(simulationId, out _))
            {
                await Clients.Caller.SendAsync("Error", "Invalid simulation ID format");
                return;
            }

            var groupName = GetSimulationGroupName(simulationId);
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);

            _logger.LogDebug("Client {ConnectionId} left simulation {SimulationId}", 
                Context.ConnectionId, simulationId);

            await Clients.Caller.SendAsync("LeftSimulation", new
            {
                SimulationId = simulationId,
                Message = "Successfully left simulation"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error leaving simulation {SimulationId} for connection {ConnectionId}", 
                simulationId, Context.ConnectionId);
            await Clients.Caller.SendAsync("Error", "Failed to leave simulation");
        }
    }

    /// <summary>
    /// Gets current status of a simulation
    /// </summary>
    /// <param name="simulationId">ID of the simulation</param>
    public async Task GetSimulationStatus(string simulationId)
    {
        try
        {
            if (!Guid.TryParse(simulationId, out var id))
            {
                await Clients.Caller.SendAsync("Error", "Invalid simulation ID format");
                return;
            }

            var simulation = await _simulationService.GetSimulationAsync(id);
            if (simulation == null)
            {
                await Clients.Caller.SendAsync("Error", $"Simulation {simulationId} not found");
                return;
            }

            var metrics = await _simulationService.GetSimulationMetricsAsync(id);
            var status = new
            {
                SimulationId = simulationId,
                Name = simulation.Name,
                Status = simulation.Status.ToString(),
                Algorithm = simulation.ConsensusAlgorithm.ToString(),
                CurrentRound = metrics?.ConsensusRounds ?? 0,
                TotalRounds = simulation.MaxRounds ?? CalculateExpectedRounds(simulation),
                ElapsedTime = simulation.GetDuration(),
                NodeCount = simulation.NodeCount,
                ByzantineNodeCount = simulation.ByzantineNodeCount,
                CreatedAt = simulation.CreatedAt,
                StartedAt = simulation.StartedAt,
                CompletedAt = simulation.CompletedAt,
                Metrics = metrics
            };

            await Clients.Caller.SendAsync("SimulationStatus", status);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error getting status for simulation {SimulationId}", simulationId);
            await Clients.Caller.SendAsync("Error", "Failed to get simulation status");
        }
    }

    /// <summary>
    /// Subscribes to all simulation updates (for dashboard overview)
    /// </summary>
    public async Task SubscribeToAllSimulations()
    {
        try
        {
            const string allSimulationsGroup = "AllSimulations";
            await Groups.AddToGroupAsync(Context.ConnectionId, allSimulationsGroup);

            _logger.LogDebug("Client {ConnectionId} subscribed to all simulations", Context.ConnectionId);

            // Send current state of all active simulations
            var simulations = await _simulationService.GetSimulationsAsync();
            var activeSimulations = simulations
                .Where(s => s.Status is SimulationStatus.Running or SimulationStatus.Paused or SimulationStatus.Starting)
                .ToList();

            await Clients.Caller.SendAsync("AllSimulationsUpdate", new
            {
                ActiveSimulations = activeSimulations.Count,
                TotalSimulations = simulations.Count(),
                Simulations = activeSimulations.Select(s => new
                {
                    Id = s.Id,
                    Name = s.Name,
                    Status = s.Status.ToString(),
                    Algorithm = s.ConsensusAlgorithm.ToString(),
                    NodeCount = s.NodeCount,
                    Progress = s.Progress,
                    ElapsedTime = s.GetDuration()?.TotalSeconds ?? 0
                })
            });

            await Clients.Caller.SendAsync("SubscribedToAllSimulations", new
            {
                Message = "Successfully subscribed to all simulation updates",
                ActiveSimulations = activeSimulations.Count
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error subscribing to all simulations for connection {ConnectionId}", 
                Context.ConnectionId);
            await Clients.Caller.SendAsync("Error", "Failed to subscribe to all simulations");
        }
    }

    /// <summary>
    /// Unsubscribes from all simulation updates
    /// </summary>
    public async Task UnsubscribeFromAllSimulations()
    {
        try
        {
            const string allSimulationsGroup = "AllSimulations";
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, allSimulationsGroup);

            _logger.LogDebug("Client {ConnectionId} unsubscribed from all simulations", Context.ConnectionId);

            await Clients.Caller.SendAsync("UnsubscribedFromAllSimulations", new
            {
                Message = "Successfully unsubscribed from all simulation updates"
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error unsubscribing from all simulations for connection {ConnectionId}", 
                Context.ConnectionId);
            await Clients.Caller.SendAsync("Error", "Failed to unsubscribe from all simulations");
        }
    }

    /// <summary>
    /// Handles client disconnection
    /// </summary>
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        _logger.LogDebug("Client {ConnectionId} disconnected", Context.ConnectionId);

        if (exception != null)
        {
            _logger.LogWarning(exception, "Client {ConnectionId} disconnected with error", Context.ConnectionId);
        }

        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Handles client connection
    /// </summary>
    public override async Task OnConnectedAsync()
    {
        _logger.LogDebug("Client {ConnectionId} connected", Context.ConnectionId);
        
        await Clients.Caller.SendAsync("Connected", new
        {
            ConnectionId = Context.ConnectionId,
            Message = "Successfully connected to simulation hub",
            Timestamp = DateTime.UtcNow
        });

        await base.OnConnectedAsync();
    }

    /// <summary>
    /// SignalR group for one simulation. Every sender must use this helper.
    /// </summary>
    public static string GroupName(Guid simulationId) => $"Simulation_{simulationId}";

    private static string GetSimulationGroupName(string simulationId) =>
        Guid.TryParse(simulationId, out var id) ? GroupName(id) : $"Simulation_{simulationId}";

    /// <summary>
    /// Calculates simulation progress percentage based on time elapsed or rounds completed
    /// </summary>
    /// <param name="simulation">Simulation entity</param>
    /// <returns>Progress percentage (0-100)</returns>
    private static double CalculateProgress(Core.Entities.SimulationRun simulation)
    {
        if (simulation.Status == Core.Enums.SimulationStatus.Completed)
            return 100.0;

        if (simulation.DurationSeconds.HasValue && simulation.StartedAt.HasValue)
        {
            var elapsedTime = DateTime.UtcNow - simulation.StartedAt.Value;
            var totalDuration = TimeSpan.FromSeconds(simulation.DurationSeconds.Value);
            return Math.Min(100.0, (elapsedTime.TotalSeconds / totalDuration.TotalSeconds) * 100.0);
        }

        if (simulation.TargetBlockCount.HasValue)
        {
            var completedBlocks = simulation.Blocks?.Count ?? 0;
            return Math.Min(100.0, ((double)completedBlocks / simulation.TargetBlockCount.Value) * 100.0);
        }

        // Default fallback based on rounds
        var completedRounds = simulation.ConsensusRounds?.Count ?? 0;
        var expectedRounds = CalculateExpectedRounds(simulation);
        return Math.Min(100.0, ((double)completedRounds / expectedRounds) * 100.0);
    }

    /// <summary>
    /// Calculates expected number of rounds based on simulation configuration
    /// </summary>
    /// <param name="simulation">Simulation entity</param>
    /// <returns>Expected number of rounds</returns>
    private static int CalculateExpectedRounds(Core.Entities.SimulationRun simulation)
    {
        if (simulation.DurationSeconds.HasValue)
        {
            var durationMs = simulation.DurationSeconds.Value * 1000;
            return (int)Math.Ceiling((double)durationMs / simulation.BlockTimeMs);
        }

        // Default estimation if duration or block time is not specified
        return 100;
    }
}