using Consensus.Core.Entities;
using Consensus.Core.Enums;
using Consensus.Core.Simulation;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Models;

/// <summary>
/// Request model for creating a new simulation
/// </summary>
public record CreateSimulationRequest
{
    public const int MaxNodes = 100;

    public string Name { get; init; } = string.Empty;
    public ConsensusAlgorithm Algorithm { get; init; }
    public int NodeCount { get; init; }
    public int ByzantineNodeCount { get; init; }

    /// <summary>Virtual-time cap in seconds; only used when <see cref="MaxRounds"/> is not set.</summary>
    public int DurationSeconds { get; init; }
    public NetworkTopologyType NetworkTopology { get; init; }
    public int BlockTimeMs { get; init; }
    public int TransactionsPerBlock { get; init; }
    public int NetworkLatencyMs { get; init; }
    public int? RandomSeed { get; init; }
    public int? MaxRounds { get; init; }

    /// <summary>
    /// Lifts the protocol's fault bound so a lab can show what breaks beyond it
    /// (for example more than f Byzantine replicas in PBFT).
    /// </summary>
    public bool LabMode { get; init; }

    /// <summary>Faults applied at a given virtual time or round (EXPERIMENT_PROTOCOL S5 shape).</summary>
    public List<FaultCommand> Faults { get; init; } = new();

    public Dictionary<string, object> AlgorithmConfiguration { get; init; } = new();

    public static int MaxByzantine(ConsensusAlgorithm algorithm, int nodeCount, bool labMode) =>
        labMode
            ? Math.Max(0, nodeCount - 1)
            : algorithm == ConsensusAlgorithm.PracticalByzantineFaultTolerance
                ? Math.Max(0, (nodeCount - 1) / 3)
                : Math.Max(0, (nodeCount - 1) / 2);

    public IEnumerable<string> Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(Name))
            errors.Add("Name is required");

        var minimum = Algorithm == ConsensusAlgorithm.PracticalByzantineFaultTolerance ? 4 : 3;
        if (NodeCount < minimum)
            errors.Add($"At least {minimum} nodes are required");
        if (NodeCount > MaxNodes)
            errors.Add($"At most {MaxNodes} nodes are supported");

        if (ByzantineNodeCount < 0)
            errors.Add("Byzantine node count cannot be negative");
        var maxByzantine = MaxByzantine(Algorithm, NodeCount, LabMode);
        if (ByzantineNodeCount > maxByzantine)
        {
            errors.Add(Algorithm == ConsensusAlgorithm.PracticalByzantineFaultTolerance && !LabMode
                ? $"PBFT tolerates f = ⌊(n−1)/3⌋ = {maxByzantine} Byzantine replicas; enable Lab mode to exceed it"
                : $"At most {maxByzantine} Byzantine nodes are allowed{(LabMode ? string.Empty : "; enable Lab mode to exceed it")}");
        }

        if (MaxRounds is < 1 or > 100_000)
            errors.Add("Max rounds must be between 1 and 100000");
        if (DurationSeconds < 0)
            errors.Add("Duration cannot be negative");
        if (BlockTimeMs is < 0 or > 600_000 || BlockTimeMs is > 0 and < 100)
            errors.Add("Block time must be between 100 ms and 600000 ms");
        if (NetworkLatencyMs is < 0 or > 10_000)
            errors.Add("Network latency must be between 0 and 10000 ms");

        if (SimulationFactory.Supported.Contains(Algorithm))
        {
            var protocol = SimulationFactory.CreateProtocol(Algorithm);
            var (_, behavior, _, _) = EngineConfig.ParseAlgorithmConfiguration(AlgorithmConfiguration);
            if (behavior != null && !protocol.ByzantineBehaviors.Contains(behavior))
                errors.Add($"Unknown Byzantine behaviour '{behavior}' for {protocol.ShortName}; choose {string.Join(" or ", protocol.ByzantineBehaviors)}");
            foreach (var fault in Faults ?? [])
            {
                if (!FaultTypes.All.Contains(fault.Type))
                    errors.Add($"Unknown fault type '{fault.Type}'");
                else if (fault.Type == FaultTypes.Byzantine && fault.Behavior != null && !protocol.ByzantineBehaviors.Contains(fault.Behavior))
                    errors.Add($"Unknown Byzantine behaviour '{fault.Behavior}' for {protocol.ShortName}");
            }
        }

        return errors;
    }
}

/// <summary>
/// Event arguments for simulation status changes
/// </summary>
public class SimulationStatusChangedEventArgs : EventArgs
{
    public SimulationRun Simulation { get; }

    public SimulationStatusChangedEventArgs(SimulationRun simulation)
    {
        Simulation = simulation;
    }
}

/// <summary>
/// Raised when a round has been planned and persisted. The trace is what the theatre animates.
/// </summary>
public class RoundCompletedEventArgs : EventArgs
{
    public SimulationRun Simulation { get; }
    public ConsensusRound Round { get; }
    public RoundTrace Trace { get; }

    public RoundCompletedEventArgs(SimulationRun simulation, ConsensusRound round, RoundTrace trace)
    {
        Simulation = simulation;
        Round = round;
        Trace = trace;
    }
}

/// <summary>Raised when playback state changes (pause, speed, step, segment boundaries).</summary>
public class ClockChangedEventArgs : EventArgs
{
    public Guid SimulationId { get; }
    public ClockState Clock { get; }

    public ClockChangedEventArgs(Guid simulationId, ClockState clock)
    {
        SimulationId = simulationId;
        Clock = clock;
    }
}

/// <summary>
/// Simulation metrics data model
/// </summary>
public record SimulationMetrics
{
    public int TotalNodes { get; init; }
    public int ActiveNodes { get; init; }
    public int ConsensusRounds { get; init; }
    public int TotalBlocks { get; init; }
    public double AverageBlockTime { get; init; }
    public int TotalTransactions { get; init; }
    public double NetworkLatency { get; init; }
    public double FaultTolerance { get; init; }
    public double ThroughputTps { get; init; }
    public Dictionary<string, object> Engine { get; init; } = new();
}

/// <summary>Everything the theatre needs to join a run mid-flight.</summary>
public sealed record TheatreSnapshot(
    Guid SimulationId,
    string Status,
    TraceHeader Header,
    IReadOnlyList<RoundTrace> Rounds,
    ClockState Clock,
    Dictionary<string, object> Metrics);
