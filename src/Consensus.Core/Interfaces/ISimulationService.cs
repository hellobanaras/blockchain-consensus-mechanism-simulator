using Consensus.Core.Entities;
using Consensus.Core.Models;
using Consensus.Core.Simulation.Engine;

namespace Consensus.Core.Interfaces;

/// <summary>
/// Interface for the simulation service that manages consensus simulations
/// </summary>
public interface ISimulationService
{
    /// <summary>
    /// Creates a new simulation with the specified parameters
    /// </summary>
    Task<SimulationRun> CreateSimulationAsync(CreateSimulationRequest request);

    /// <summary>
    /// Starts an existing simulation
    /// </summary>
    Task<bool> StartSimulationAsync(Guid simulationId);

    /// <summary>
    /// Stops a running simulation
    /// </summary>
    Task<bool> StopSimulationAsync(Guid simulationId);

    /// <summary>
    /// Gets the current status of a simulation
    /// </summary>
    Task<SimulationRun?> GetSimulationAsync(Guid simulationId);

    /// <summary>
    /// Gets all simulations for a user or all simulations
    /// </summary>
    Task<IEnumerable<SimulationRun>> GetSimulationsAsync();

    /// <summary>
    /// Deletes a simulation and all its associated data
    /// </summary>
    Task<bool> DeleteSimulationAsync(Guid simulationId);

    /// <summary>
    /// Gets real-time metrics for a running simulation
    /// </summary>
    Task<SimulationMetrics?> GetSimulationMetricsAsync(Guid simulationId);

    /// <summary>Freezes playback mid-round; no further rounds are planned until resumed.</summary>
    Task<bool> PauseSimulationAsync(Guid simulationId);

    Task<bool> ResumeSimulationAsync(Guid simulationId);

    /// <summary>While paused: plays the rest of the current round, or the next round, then pauses again.</summary>
    Task<bool> StepSimulationAsync(Guid simulationId);

    /// <summary>
    /// Changes playback. <paramref name="rate"/> multiplies the paced speed; auto-pace slows
    /// message flights and compresses idle time; batch runs as fast as possible without animation.
    /// </summary>
    Task<bool> SetPlaybackAsync(Guid simulationId, double? rate, bool? autoPace, bool? batch);

    /// <summary>Queues a fault; it takes effect at the start of the next round.</summary>
    Task<bool> InjectFaultAsync(Guid simulationId, FaultCommand command);

    /// <summary>Queues a protocol rule change; it takes effect at the start of the next round.</summary>
    Task<bool> SetPolicyAsync(Guid simulationId, string key, double value);

    /// <summary>Header, recent round traces, clock and metrics for a viewer joining mid-run.</summary>
    TheatreSnapshot? GetTheatreSnapshot(Guid simulationId, int maxRounds = 30);

    /// <summary>
    /// Event triggered when simulation status changes
    /// </summary>
    event EventHandler<SimulationStatusChangedEventArgs>? SimulationStatusChanged;

    /// <summary>
    /// Event triggered when a consensus round completes
    /// </summary>
    event EventHandler<RoundCompletedEventArgs>? RoundCompleted;

    /// <summary>Raised whenever playback position, speed or pause state changes.</summary>
    event EventHandler<ClockChangedEventArgs>? ClockChanged;
}
