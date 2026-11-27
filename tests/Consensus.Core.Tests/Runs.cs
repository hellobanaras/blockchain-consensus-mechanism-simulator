using Consensus.Core.Enums;
using Consensus.Core.Models;
using Consensus.Core.Simulation;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Tests;

internal static class Runs
{
    public const ConsensusAlgorithm Pbft = ConsensusAlgorithm.PracticalByzantineFaultTolerance;
    public const ConsensusAlgorithm Pow = ConsensusAlgorithm.ProofOfWork;
    public const ConsensusAlgorithm Pos = ConsensusAlgorithm.ProofOfStake;
    public const ConsensusAlgorithm Dpos = ConsensusAlgorithm.DelegatedProofOfStake;
    public const ConsensusAlgorithm Poet = ConsensusAlgorithm.ProofOfElapsedTime;

    public static readonly ConsensusAlgorithm[] All = SimulationFactory.Supported;

    public static CreateSimulationRequest Request(
        ConsensusAlgorithm algorithm,
        int nodes = 7,
        int rounds = 20,
        int byzantine = 0,
        string? behavior = null,
        bool lab = false,
        int seed = 42,
        int latencyMs = 50,
        int blockMs = 2000,
        NetworkTopologyType topology = NetworkTopologyType.FullMesh,
        Dictionary<string, object>? config = null,
        List<FaultCommand>? faults = null)
    {
        var configuration = new Dictionary<string, object>(config ?? new Dictionary<string, object>());
        if (behavior != null) configuration["byzantineBehavior"] = behavior;
        return new CreateSimulationRequest
        {
            Name = "test",
            Algorithm = algorithm,
            NodeCount = nodes,
            ByzantineNodeCount = byzantine,
            LabMode = lab,
            MaxRounds = rounds,
            RandomSeed = seed,
            NetworkLatencyMs = latencyMs,
            BlockTimeMs = blockMs,
            NetworkTopology = topology,
            AlgorithmConfiguration = configuration,
            Faults = faults ?? new List<FaultCommand>()
        };
    }

    public static SimulationEngine Engine(CreateSimulationRequest request)
    {
        Assert.Empty(request.Validate());
        return SimulationFactory.CreateEngine(request, request.RandomSeed ?? 42);
    }

    public static (SimulationEngine Engine, List<RoundTrace> Traces) Run(CreateSimulationRequest request)
    {
        var engine = Engine(request);
        var traces = new List<RoundTrace>();
        while (!engine.Finished) traces.Add(engine.PlanNextRound());
        return (engine, traces);
    }

    public static double Metric(SimulationEngine engine, string key) => Convert.ToDouble(engine.GetMetrics()[key]);

    public static int Count(IEnumerable<RoundTrace> traces, TraceKind kind) =>
        traces.Sum(t => t.Events.Count(e => e.Kind == kind));
}
