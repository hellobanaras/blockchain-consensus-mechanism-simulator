using Consensus.Core.Enums;
using Consensus.Core.Interfaces;
using Consensus.Core.Models;
using Consensus.Core.Protocols;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Simulation;

public static class SimulationFactory
{
    public const string EngineVersion = "theatre-1";

    public static readonly ConsensusAlgorithm[] Supported =
    [
        ConsensusAlgorithm.ProofOfWork,
        ConsensusAlgorithm.ProofOfStake,
        ConsensusAlgorithm.DelegatedProofOfStake,
        ConsensusAlgorithm.PracticalByzantineFaultTolerance,
        ConsensusAlgorithm.ProofOfElapsedTime
    ];

    /// <summary>Accepts a short name ("PBFT", "PoW"), the enum name, or its number.</summary>
    public static bool TryParseAlgorithm(string? name, out ConsensusAlgorithm algorithm)
    {
        algorithm = default;
        if (string.IsNullOrWhiteSpace(name)) return false;
        foreach (var candidate in Supported)
        {
            if (!string.Equals(CreateProtocol(candidate).ShortName, name.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            algorithm = candidate;
            return true;
        }
        return Enum.TryParse(name.Trim(), true, out algorithm) && Supported.Contains(algorithm);
    }

    public static IConsensusProtocol CreateProtocol(ConsensusAlgorithm algorithm) => algorithm switch
    {
        ConsensusAlgorithm.ProofOfWork => new PowProtocol(),
        ConsensusAlgorithm.ProofOfStake => new PosProtocol(),
        ConsensusAlgorithm.DelegatedProofOfStake => new DposProtocol(),
        ConsensusAlgorithm.PracticalByzantineFaultTolerance => new PbftProtocol(),
        ConsensusAlgorithm.ProofOfElapsedTime => new PoetProtocol(),
        _ => throw new NotSupportedException($"Consensus algorithm {algorithm} is not implemented")
    };

    public static EngineConfig BuildConfig(CreateSimulationRequest request, int seed)
    {
        var (policies, behavior, attackerShare, byzantineNodes) =
            EngineConfig.ParseAlgorithmConfiguration(request.AlgorithmConfiguration);
        var jitter = policies.Remove("jitter", out var j) ? j : 0.1;

        var blockMs = request.BlockTimeMs > 0 ? request.BlockTimeMs : 2000;
        var maxRounds = request.MaxRounds ?? (request.DurationSeconds > 0
            ? (int)Math.Ceiling(request.DurationSeconds * 1000.0 / blockMs)
            : 100);
        string? payloadMode = null;
        var flParticipants = 10;
        if (request.AlgorithmConfiguration != null)
        {
            if (request.AlgorithmConfiguration.TryGetValue("payloadMode", out var pm))
                payloadMode = pm?.ToString();
            if (request.AlgorithmConfiguration.TryGetValue("participantCount", out var pc) &&
                int.TryParse(pc?.ToString(), out var n) && n > 0)
                flParticipants = n;
        }

        return new EngineConfig
        {
            Algorithm = request.Algorithm,
            NodeCount = request.NodeCount,
            ByzantineCount = request.ByzantineNodeCount,
            ByzantineBehavior = behavior,
            ByzantineNodes = byzantineNodes,
            Seed = seed,
            Topology = request.NetworkTopology,
            LatencyMs = request.NetworkLatencyMs > 0 ? request.NetworkLatencyMs : 50,
            Jitter = jitter,
            BlockTimeMs = blockMs,
            TxPerBlock = request.TransactionsPerBlock > 0 ? request.TransactionsPerBlock : 10,
            MaxRounds = maxRounds,
            LabMode = request.LabMode,
            AttackerShare = attackerShare,
            Policies = policies,
            FaultSchedule = request.Faults?.ToList() ?? new List<FaultCommand>(),
            PayloadMode = payloadMode,
            FlParticipants = flParticipants
        };
    }

    public static SimulationEngine CreateEngine(CreateSimulationRequest request, int seed, IReadOnlyList<Guid>? nodeIds = null) =>
        new(BuildConfig(request, seed), CreateProtocol(request.Algorithm), nodeIds);

    /// <summary>Plays a run to the end in batch mode, pacing each round as live playback would.</summary>
    public static (SimulationEngine Engine, List<RoundTrace> Rounds) Play(CreateSimulationRequest request, int seed)
    {
        var engine = CreateEngine(request, seed);
        var rounds = new List<RoundTrace>();
        while (!engine.Finished)
        {
            var trace = engine.PlanNextRound();
            trace.Pace = Pacer.Compute(trace, engine.Header.LatencyMs, autoPace: true);
            rounds.Add(trace);
        }
        return (engine, rounds);
    }
}
