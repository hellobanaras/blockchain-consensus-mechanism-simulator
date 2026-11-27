using System.Globalization;
using Consensus.Core.Enums;
using Consensus.Core.Models;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Simulation.Teaching;

/// <summary>A fault schedule Compare applies to every protocol at the same virtual time.</summary>
public sealed record ComparisonScenario(string Id, string Title, string[] Notice);

/// <summary>
/// One Compare setup: every protocol gets the same seed, size, links, cadence and fault
/// schedule. The key encodes the whole setup, so a URL is enough to rebuild the traces.
/// </summary>
public sealed record ComparisonSetup(
    IReadOnlyList<ConsensusAlgorithm> Protocols, int Nodes, int LatencyMs, int BlockMs, int Seed, int Seconds, string Scenario)
{
    public static readonly int[] NodeChoices = [4, 7, 10, 13, 16];
    public static readonly int[] LatencyChoices = [20, 50, 100, 250];
    public static readonly int[] BlockChoices = [500, 1000, 2000];
    public static readonly int[] SecondChoices = [12, 20, 30];

    /// <summary>
    /// PBFT gives up on a stalled batch after this many failed views (default 4). Rounds are
    /// planned from their starting state, so a shorter stall lets recovered replicas rejoin
    /// soon after a fault ends instead of after four doubled timeouts.
    /// </summary>
    public const int PbftViewChanges = 2;

    public static ComparisonSetup Default { get; } = new(
        [ConsensusAlgorithm.PracticalByzantineFaultTolerance, ConsensusAlgorithm.ProofOfWork, ConsensusAlgorithm.ProofOfStake],
        7, 50, 1000, 7, 20, "healthy");

    public static IReadOnlyList<ComparisonScenario> Scenarios { get; } =
    [
        new("healthy", "Healthy network",
        [
            "PBFT makes a block final within a few message delays. PoW waits for three blocks on top of it, and PoS for two justified epochs.",
            "PBFT pays for that speed in messages: every replica talks to every other replica in each phase.",
            "PBFT's primary proposes every block until a view change, so its leader Gini is the highest."
        ]),
        new("crash-f", "Crash f nodes",
        [
            "PBFT tolerates f crashed replicas, so it keeps committing a block every interval.",
            "Its messages per block drop: crashed replicas send nothing.",
            "PoW and PoS lose some hash power or stake, but keep making progress."
        ]),
        new("crash-f1", "Crash f + 1 nodes",
        [
            "One crash beyond f stops PBFT: no quorum of 2f + 1 can form, so it halts rather than risk safety.",
            "PoW keeps producing blocks: it chooses liveness.",
            "PoS finality depends on stake: check how much stake these nodes hold. A node-count fault threshold does not establish a stake threshold.",
            "A view change also needs 2f + 1 votes, so none completes. Once the nodes recover, PBFT resumes under a new primary."
        ]),
        new("partition", "Network partition",
        [
            "PBFT halts: neither half holds a quorum of 2f + 1.",
            "PoW keeps mining on both sides, so the chain forks. When the network heals, the shorter branch is orphaned.",
            "PoS may build on both sides; a component without a two-thirds stake quorum cannot finalize checkpoints.",
            "PBFT finality and PoW confirmation depth are different promises. A PoW block marked settled can still be reverted by a longer competing chain."
        ]),
        new("slow", "Slow links",
        [
            "Slow links outlast PBFT's view timer: replicas suspect the primary and change views.",
            "Each view change costs messages, and the newest block's finality lag jumps until the links recover.",
            "PoS and DPoS keep their slot clock, so their block rate holds while blocks still arrive within a slot."
        ])
    ];

    public ComparisonScenario Details => Scenarios.FirstOrDefault(s => s.Id == Scenario) ?? Scenarios[0];

    /// <summary>The largest number of faulty nodes BFT tolerates at this size.</summary>
    public int F => (Nodes - 1) / 3;

    public double FaultAtSeconds => 4 * BlockMs / 1000.0;

    public double FaultSeconds => 5 * BlockMs / 1000.0;

    public string Key => string.Join('.',
        string.Join('-', Protocols.Select(ShortName)),
        $"n{Nodes}", $"l{LatencyMs}", $"b{BlockMs}", $"s{Seed}", $"d{Seconds}", Scenario);

    public static string ShortName(ConsensusAlgorithm algorithm) => SimulationFactory.CreateProtocol(algorithm).ShortName;

    public string Describe() => Scenario switch
    {
        "crash-f" => $"At {Time(FaultAtSeconds)}, {Count(Math.Max(F, 1), "node")} of {Nodes} crash for {Time(FaultSeconds)}: as many as BFT tolerates (f = {F}).",
        "crash-f1" => $"At {Time(FaultAtSeconds)}, {Count(F + 1, "node")} of {Nodes} crash for {Time(FaultSeconds)}: one more than BFT tolerates (f = {F}).",
        "partition" => $"At {Time(FaultAtSeconds)}, the network splits into two halves for {Time(FaultSeconds)}.",
        "slow" => $"At {Time(FaultAtSeconds)}, every link becomes five times slower for {Time(FaultSeconds)}.",
        _ => "Every node stays up and every link works."
    };

    /// <summary>A few words for the fault, for the transport; null when the network stays healthy.</summary>
    public string? FaultLabel => Scenario switch
    {
        "crash-f" => $"{Count(Math.Max(F, 1), "node")} down",
        "crash-f1" => $"{Count(F + 1, "node")} down",
        "partition" => "network split",
        "slow" => "links 5× slower",
        _ => null
    };

    public List<FaultCommand> Faults()
    {
        int[] Last(int count) => Enumerable.Range(Nodes - count, count).ToArray();
        FaultCommand Timed(FaultCommand fault) => fault with { TriggerAtSeconds = FaultAtSeconds, DurationSeconds = FaultSeconds };
        return Scenario switch
        {
            "crash-f" => [Timed(new FaultCommand { Type = FaultTypes.Crash, Nodes = Last(Math.Max(F, 1)) })],
            "crash-f1" => [Timed(new FaultCommand { Type = FaultTypes.Crash, Nodes = Last(F + 1) })],
            "partition" => [Timed(new FaultCommand { Type = FaultTypes.Partition, AffectedNodeFraction = 0.5 })],
            "slow" => [Timed(new FaultCommand { Type = FaultTypes.Latency, LatencyScale = 5 })],
            _ => []
        };
    }

    public CreateSimulationRequest Request(ConsensusAlgorithm algorithm) => new()
    {
        Name = $"Compare {ShortName(algorithm)}",
        Algorithm = algorithm,
        NodeCount = Nodes,
        NetworkTopology = NetworkTopologyType.FullMesh,
        BlockTimeMs = BlockMs,
        TransactionsPerBlock = 10,
        NetworkLatencyMs = LatencyMs,
        RandomSeed = Seed,
        MaxRounds = 400,
        Faults = Faults(),
        AlgorithmConfiguration = algorithm == ConsensusAlgorithm.PracticalByzantineFaultTolerance
            ? new Dictionary<string, object> { ["maxViewChanges"] = PbftViewChanges }
            : new Dictionary<string, object>()
    };

    public static bool TryParse(string? key, out ComparisonSetup setup)
    {
        setup = Default;
        var parts = key?.Split('.') ?? [];
        if (parts.Length != 7) return false;

        var protocols = new List<ConsensusAlgorithm>();
        foreach (var name in parts[0].Split('-'))
        {
            if (!SimulationFactory.TryParseAlgorithm(name, out var algorithm) || protocols.Contains(algorithm)) return false;
            protocols.Add(algorithm);
        }
        if (protocols.Count is < 2 or > 5) return false;

        if (!Number(parts[1], 'n', 4, 16, out var nodes)
            || !Number(parts[2], 'l', 10, 500, out var latency)
            || !Number(parts[3], 'b', 250, 5000, out var block)
            || !Number(parts[4], 's', 0, 999_999, out var seed)
            || !Number(parts[5], 'd', 5, 120, out var seconds)
            || Scenarios.All(s => s.Id != parts[6]))
            return false;

        setup = new ComparisonSetup(protocols, nodes, latency, block, seed, seconds, parts[6]);
        return true;
    }

    /// <summary>Plays one protocol for the setup's virtual duration, so every run covers the same time.</summary>
    public static ComparisonRun Play(ComparisonSetup setup, ConsensusAlgorithm algorithm)
    {
        var engine = SimulationFactory.CreateEngine(setup.Request(algorithm), setup.Seed);
        var rounds = new List<RoundTrace>();
        var points = new List<ComparisonPoint>();
        while (!engine.Finished && (rounds.Count == 0 || rounds[^1].EndT < setup.Seconds * 1000.0))
        {
            var trace = engine.PlanNextRound();
            trace.Pace = Pacer.Compute(trace, engine.Header.LatencyMs, autoPace: true);
            rounds.Add(trace);
            var last = engine.Context.Chain.LastFinal();
            var lastLag = last?.FinalizedT is { } finalizedT ? finalizedT - last.T : 0;
            points.Add(ComparisonPoint.From(trace.Round, trace.EndT, lastLag, engine.GetMetrics()));
        }
        return new ComparisonRun(engine.Header, rounds, points);
    }

    internal static bool Number(string part, char prefix, int min, int max, out int value)
    {
        value = 0;
        return part.Length > 1 && part[0] == prefix
            && int.TryParse(part.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value >= min && value <= max;
    }

    private static string Time(double s) => $"{s.ToString("0.#", CultureInfo.InvariantCulture)} s";

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";
}

public sealed record ComparisonRun(TraceHeader Header, List<RoundTrace> Rounds, List<ComparisonPoint> Points)
{
    /// <summary>The metrics as of virtual time t: the last round that had ended by then.</summary>
    public ComparisonPoint? PointAt(double t)
    {
        ComparisonPoint? found = null;
        foreach (var point in Points)
        {
            if (point.T > t) break;
            found = point;
        }
        return found;
    }
}

/// <summary>
/// The engine's metrics after one round, for the Compare table at any playhead.
/// <see cref="LastFinalityLagMs"/> is the newest final block's lag, so it moves while a fault is
/// active; <see cref="FinalityLagMs"/> is the median over every final block so far.
/// </summary>
public sealed record ComparisonPoint(
    long Round, double T, int FinalHeight, int Blocks, double ThroughputTps, double FinalityLagMs,
    double LastFinalityLagMs, double MessagesPerBlock, double LeaderGini, int Orphans, int Reorgs, int ViewChanges,
    int SlotsMissed, int SafetyViolations)
{
    public static ComparisonPoint From(long round, double t, double lastLag, IReadOnlyDictionary<string, object> m) => new(
        round, t, Int(m, "finalizedHeight"), Int(m, "blocks"), Num(m, "throughputTps"), Num(m, "finalityLagP50"),
        Math.Round(lastLag, 1), Num(m, "messagesPerBlock"), Num(m, "leaderGini"), Int(m, "orphans"), Int(m, "reorgs"),
        Int(m, "viewChanges"), Int(m, "slotsMissed"), Int(m, "safetyViolations"));

    private static double Num(IReadOnlyDictionary<string, object> m, string key) =>
        m.TryGetValue(key, out var value) ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : 0;

    private static int Int(IReadOnlyDictionary<string, object> m, string key) => (int)Math.Round(Num(m, key));
}
