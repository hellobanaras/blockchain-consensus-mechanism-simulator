using Consensus.Core.Enums;
using Consensus.Core.Models;
using Consensus.Core.Simulation.Engine;

namespace Consensus.Core.Simulation.Teaching;

/// <summary>
/// A moment worth jumping to: the <see cref="Nth"/> event of <see cref="Kind"/> (optionally
/// narrowed by message phase or data fields), shown <see cref="Delta"/> virtual ms later.
/// </summary>
public sealed record Chapter(string Label, string Kind, int Nth = 0, double Delta = 0,
    string? Phase = null, IReadOnlyDictionary<string, object>? Data = null)
{
    /// <summary>The declarative spec understood by the theatre's <c>jump</c> and <c>watch</c>.</summary>
    public object Spec => new { kind = Kind, nth = Nth, delta = Delta, phase = Phase, data = Data };
}

public sealed record TeachingScenario(string Key, string Title, string Summary, CreateSimulationRequest Request,
    IReadOnlyList<Chapter> Chapters);

/// <summary>
/// Fixed-seed runs the Learn pages replay, one per protocol, each staged so the moments
/// the page explains (a fork, a slashing, a view change, ...) happen within a few rounds.
/// </summary>
public static class TeachingScenarios
{
    public static IReadOnlyDictionary<string, TeachingScenario> All { get; } = new[]
    {
        new TeachingScenario("pow-basics", "Proof of Work: the mining race",
            "Eight miners with unequal hash power race over slow 220 ms links, so two of them sometimes find a block at almost the same moment.",
            Request("PoW basics", ConsensusAlgorithm.ProofOfWork, nodes: 8, seed: 11, rounds: 14, latencyMs: 220, blockMs: 600),
            [
                new("A block is found", "BlockFound", Delta: 40),
                new("Two winners: a fork", "Fork", Delta: 110),
                new("The losing block is orphaned", "Orphan"),
                new("The winner, three blocks deep: settled", "Finalized", Nth: 5)
            ]),
        new TeachingScenario("pos-basics", "Proof of Stake: lottery, slashing and finality",
            "Eight validators win slots in proportion to their stake. One of them signs two different blocks for the same slot.",
            Request("PoS basics", ConsensusAlgorithm.ProofOfStake, nodes: 8, seed: 14, rounds: 12, byzantine: 1,
                config: new() { ["byzantineBehavior"] = "equivocate", ["byzantineNodes"] = new[] { 1 } }),
            [
                new("Stake picks a proposer", "LeaderElected", Delta: 20),
                new("Two thirds attest", "QuorumReached"),
                new("One slot, two blocks", "Equivocation", Delta: 20),
                new("The cheater is slashed", "Slash", Delta: 30),
                new("The epoch is justified", "Checkpoint", Data: new Dictionary<string, object> { ["justified"] = true }),
                new("Two justified epochs: final", "Finalized")
            ]),
        new TeachingScenario("dpos-basics", "Delegated Proof of Stake: elections and accountability",
            "Twelve candidates, six elected witnesses taking turns. One witness keeps skipping its turn.",
            Request("DPoS basics", ConsensusAlgorithm.DelegatedProofOfStake, nodes: 12, seed: 15, rounds: 16, byzantine: 1,
                config: new() { ["byzantineBehavior"] = "skip", ["byzantineNodes"] = new[] { 8 } }),
            [
                new("Voters elect the witnesses", "Election", Delta: 30),
                new("A witness produces on its turn", "BlockFound", Nth: 1, Delta: 40),
                new("A witness misses its slot", "SlotMissed", Delta: 30),
                new("Five producers built on it: irreversible", "Finalized"),
                new("The next election votes it out", "Election", Nth: 1, Delta: 30)
            ]),
        new TeachingScenario("pbft-basics", "PBFT: three phases and a view change",
            "Seven replicas, so up to two may fail. The primary crashes in round 4.",
            Request("PBFT basics", ConsensusAlgorithm.PracticalByzantineFaultTolerance, nodes: 7, seed: 13, rounds: 8,
                faults: [new FaultCommand { Type = FaultTypes.Crash, Target = "leader", AtRound = 4, DurationSeconds = 30 }]),
            [
                new("Pre-prepare: the proposal", "MsgSend", Phase: "pre-prepare", Delta: 20),
                new("Prepare: everyone to everyone", "MsgSend", Phase: "prepare", Delta: 25),
                new("Prepared: a quorum agrees", "Prepared"),
                new("Committed: final at once", "Commit"),
                new("The primary crashes", "FaultApplied", Delta: 20),
                new("Timeout: view change", "ViewChange", Delta: 25),
                new("A new primary takes over", "NewView", Delta: 30)
            ]),
        new TeachingScenario("poet-basics", "Proof of Elapsed Time: fair waits",
            "Eight validators each wait a random time; the shortest wait wins. One validator's hardware is tampered so it always waits less.",
            Request("PoET basics", ConsensusAlgorithm.ProofOfElapsedTime, nodes: 8, seed: 16, rounds: 30, byzantine: 1,
                config: new() { ["byzantineBehavior"] = "fastTimer" }),
            [
                new("Everyone draws a wait", "TimerStart", Delta: 60),
                new("The shortest wait wins", "BlockFound", Delta: 40),
                new("Settled", "Finalized"),
                new("Too many wins: flagged", "Flagged", Delta: 30)
            ])
    }.ToDictionary(s => s.Key);

    private static CreateSimulationRequest Request(string name, ConsensusAlgorithm algorithm, int nodes, int seed, int rounds,
        int latencyMs = 50, int blockMs = 1000, int byzantine = 0, Dictionary<string, object>? config = null,
        List<FaultCommand>? faults = null) => new()
    {
        Name = name,
        Algorithm = algorithm,
        NodeCount = nodes,
        ByzantineNodeCount = byzantine,
        NetworkTopology = NetworkTopologyType.FullMesh,
        BlockTimeMs = blockMs,
        TransactionsPerBlock = 10,
        NetworkLatencyMs = latencyMs,
        RandomSeed = seed,
        MaxRounds = rounds,
        AlgorithmConfiguration = config ?? new Dictionary<string, object>(),
        Faults = faults ?? []
    };
}
