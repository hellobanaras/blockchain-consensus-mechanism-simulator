using System.Globalization;
using Consensus.Core.Enums;
using Consensus.Core.Models;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Simulation.Teaching;

/// <summary>
/// An experiment worth trying on the bench and what its seed shows. <see cref="Reference"/> is
/// the run to measure it against when that is not simply the setup without its changes.
/// </summary>
public sealed record BenchPreset(string Id, string Title, string LookFor, BenchSetup Setup, BenchSetup? Reference = null);

/// <summary>
/// One Playground experiment: a protocol on a network, an adversary, a fault and policy
/// overrides. The key encodes all of it, so a URL is enough to rebuild the run.
/// </summary>
public sealed record BenchSetup(
    ConsensusAlgorithm Protocol, int Nodes, NetworkTopologyType Topology, int LatencyMs, int BlockMs, int Seed, int Rounds,
    int Byzantine, string? Behavior, int? AttackerPercent, string Fault, bool LabMode, IReadOnlyDictionary<string, double> Policies)
{
    public const int MaxNodes = 25;
    public const int MinRounds = 10;
    public const int MaxRounds = 100;
    public const int MinLatency = 5;
    public const int MaxLatency = 500;
    public const int MinBlock = 250;
    public const int MaxBlock = 10_000;
    public const int MaxSeed = 999_999;

    public static readonly NetworkTopologyType[] Topologies =
    [
        NetworkTopologyType.FullMesh, NetworkTopologyType.Ring, NetworkTopologyType.Star, NetworkTopologyType.Tree,
        NetworkTopologyType.Grid, NetworkTopologyType.SmallWorld, NetworkTopologyType.ScaleFree, NetworkTopologyType.Random
    ];

    /// <summary>
    /// Policies that default to the block interval. The bench sets them through
    /// <see cref="BlockMs"/>, so a single field controls the protocol's cadence.
    /// </summary>
    public static readonly string[] IntervalPolicies = ["targetBlockTimeMs", "slotMs", "batchIntervalMs"];

    private static readonly IReadOnlyDictionary<string, double> NoPolicies = new SortedDictionary<string, double>(StringComparer.Ordinal);

    private static readonly Dictionary<string, string> BehaviorNotes = new()
    {
        ["PBFT.silent"] = "Sends nothing, like a crashed replica that still counts toward n.",
        ["PBFT.equivocate"] = "As primary it proposes two different blocks; as a backup it votes for every proposal.",
        ["PoW.privateChain"] = "Mines a secret chain and publishes it once it is longer than the honest chain.",
        ["PoS.equivocate"] = "Signs two blocks for one slot when it proposes, which is proof enough to slash it.",
        ["PoS.silent"] = "Never proposes or attests, so its stake helps no quorum.",
        ["DPoS.skip"] = "Misses its production turns.",
        ["DPoS.doubleSign"] = "Signs two blocks for its turn and sends one to each half of the network.",
        ["PoET.fastTimer"] = "Its tampered enclave waits only a fraction of an honest wait.",
        ["PoET.silent"] = "Never draws a timer and never relays blocks."
    };

    public static BenchSetup Default(ConsensusAlgorithm protocol) =>
        new(protocol, 7, NetworkTopologyType.FullMesh, 50, 1000, 7, 40, 0, null, null, "healthy", false, NoPolicies);

    public string ShortName => ComparisonSetup.ShortName(Protocol);

    public static int MinNodes(ConsensusAlgorithm protocol) =>
        protocol == ConsensusAlgorithm.PracticalByzantineFaultTolerance ? 4 : 3;

    public int MaxByzantine => CreateSimulationRequest.MaxByzantine(Protocol, Nodes, LabMode);

    public static string? DescribeBehavior(ConsensusAlgorithm protocol, string behavior) =>
        BehaviorNotes.GetValueOrDefault($"{ComparisonSetup.ShortName(protocol)}.{behavior}");

    public string DescribeFault() => FaultWorld.Describe();

    /// <summary>Compare's fault schedules, timed by this setup's block interval.</summary>
    private ComparisonSetup FaultWorld => ComparisonSetup.Default with { Nodes = Nodes, BlockMs = BlockMs, Scenario = Fault };

    /// <summary>The same network and seed without the adversary, fault or policy changes: the control run.</summary>
    public BenchSetup Baseline => this with
    {
        Byzantine = 0, Behavior = null, AttackerPercent = null, Fault = "healthy", LabMode = false, Policies = NoPolicies
    };

    public string Key
    {
        get
        {
            var parts = new List<string>
            {
                ShortName, $"n{Nodes}", Topology.ToString(), $"l{LatencyMs}", $"b{BlockMs}", $"s{Seed}", $"r{Rounds}", Adversary, Fault
            };
            if (LabMode) parts.Add("lab");
            if (Policies.Count > 0)
                parts.Add(string.Join(',', Policies.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={Format(p.Value)}")));
            return string.Join('~', parts);
        }
    }

    private string Adversary
    {
        get
        {
            if (Byzantine == 0) return "y0";
            var behavior = Behavior ?? SimulationFactory.CreateProtocol(Protocol).DefaultByzantineBehavior;
            return AttackerPercent is { } share ? $"y{Byzantine}-{behavior}-{share}" : $"y{Byzantine}-{behavior}";
        }
    }

    public static bool TryParse(string? key, out BenchSetup setup)
    {
        setup = Default(ConsensusAlgorithm.PracticalByzantineFaultTolerance);
        var parts = key?.Split('~') ?? [];
        if (parts.Length is < 9 or > 11 || !SimulationFactory.TryParseAlgorithm(parts[0], out var protocol)) return false;

        if (!ComparisonSetup.Number(parts[1], 'n', MinNodes(protocol), MaxNodes, out var nodes)
            || !Enum.TryParse<NetworkTopologyType>(parts[2], out var topology) || topology.ToString() != parts[2] || !Topologies.Contains(topology)
            || !ComparisonSetup.Number(parts[3], 'l', MinLatency, MaxLatency, out var latency)
            || !ComparisonSetup.Number(parts[4], 'b', MinBlock, MaxBlock, out var block)
            || !ComparisonSetup.Number(parts[5], 's', 0, MaxSeed, out var seed)
            || !ComparisonSetup.Number(parts[6], 'r', MinRounds, MaxRounds, out var rounds)
            || !TryAdversary(parts[7], protocol, nodes, out var byzantine, out var behavior, out var share)
            || ComparisonSetup.Scenarios.All(s => s.Id != parts[8]))
            return false;

        var rest = parts.Skip(9).ToList();
        var lab = rest.Count > 0 && rest[0] == "lab";
        if (lab) rest.RemoveAt(0);
        var policies = new SortedDictionary<string, double>(StringComparer.Ordinal);
        if (rest.Count > 1 || rest.Count == 1 && !TryPolicies(rest[0], policies)) return false;

        setup = new BenchSetup(protocol, nodes, topology, latency, block, seed, rounds, byzantine, behavior, share, parts[8], lab, policies);
        return true;
    }

    /// <summary>
    /// The same experiment with only the overrides the protocol knows, clamped to their ranges,
    /// and none that restate a default, so equal experiments share one key.
    /// </summary>
    public BenchSetup Normalize()
    {
        var protocol = SimulationFactory.CreateProtocol(Protocol);
        var nodes = Math.Clamp(Nodes, MinNodes(Protocol), MaxNodes);
        var byzantine = Math.Clamp(Byzantine, 0, nodes - 1);
        var basis = this with
        {
            Nodes = nodes,
            LatencyMs = Math.Clamp(LatencyMs, MinLatency, MaxLatency),
            BlockMs = Math.Clamp(BlockMs, MinBlock, MaxBlock),
            Seed = Math.Clamp(Seed, 0, MaxSeed),
            Rounds = Math.Clamp(Rounds, MinRounds, MaxRounds),
            Byzantine = byzantine,
            Behavior = byzantine == 0 ? null
                : Behavior is { } b && protocol.ByzantineBehaviors.Contains(b) ? b : protocol.DefaultByzantineBehavior,
            AttackerPercent = byzantine > 0 && Protocol == ConsensusAlgorithm.ProofOfWork && AttackerPercent is { } share
                ? Math.Clamp(share, 5, 90) : null,
            Fault = ComparisonSetup.Scenarios.Any(s => s.Id == Fault) ? Fault : "healthy",
            Policies = NoPolicies
        };

        var policies = new SortedDictionary<string, double>(StringComparer.Ordinal);
        foreach (var d in basis.Defaults())
        {
            if (IntervalPolicies.Contains(d.Key) || !Policies.TryGetValue(d.Key, out var value) || !double.IsFinite(value)) continue;
            var applied = Math.Round(Math.Clamp(value, d.Min, d.Max), 4);
            if (applied != Math.Round(d.Value, 4)) policies[d.Key] = applied;
        }
        return basis with { Policies = policies };
    }

    /// <summary>The protocol's policies on this network before any override, including its cadence one.</summary>
    public IReadOnlyList<PolicyDescriptor> Defaults() =>
        SimulationFactory.CreateEngine((this with { Policies = NoPolicies }).Request(), Seed).Header.Policies;

    public BenchSetup WithPolicy(string key, double? value)
    {
        var policies = new SortedDictionary<string, double>(Policies.ToDictionary(), StringComparer.Ordinal);
        if (value is { } v) policies[key] = v;
        else policies.Remove(key);
        return this with { Policies = policies };
    }

    public CreateSimulationRequest Request(string? name = null)
    {
        var config = Policies.ToDictionary(p => p.Key, p => (object)p.Value);
        if (Byzantine > 0)
        {
            config["byzantineBehavior"] = Behavior ?? SimulationFactory.CreateProtocol(Protocol).DefaultByzantineBehavior;
            if (AttackerPercent is { } share) config["attackerHashShare"] = share / 100.0;
        }
        return new CreateSimulationRequest
        {
            Name = name ?? $"Playground {ShortName}, {Nodes} nodes, seed {Seed}",
            Algorithm = Protocol,
            NodeCount = Nodes,
            ByzantineNodeCount = Byzantine,
            NetworkTopology = Topology,
            BlockTimeMs = BlockMs,
            TransactionsPerBlock = 10,
            NetworkLatencyMs = LatencyMs,
            RandomSeed = Seed,
            MaxRounds = Rounds,
            LabMode = LabMode,
            Faults = FaultWorld.Faults(),
            AlgorithmConfiguration = config
        };
    }

    public IReadOnlyList<string> Validate() => Request().Validate().ToList();

    public BenchRun Play()
    {
        var (engine, rounds) = SimulationFactory.Play(Request(), Seed);
        return new BenchRun(engine.Header, rounds, engine.GetMetrics());
    }

    public static IReadOnlyList<BenchPreset> Presets { get; } = BuildPresets();

    private static List<BenchPreset> BuildPresets()
    {
        var pbft = Default(ConsensusAlgorithm.PracticalByzantineFaultTolerance);
        var pow = Default(ConsensusAlgorithm.ProofOfWork) with { Nodes = 8 };
        var pos = Default(ConsensusAlgorithm.ProofOfStake);
        var dpos = Default(ConsensusAlgorithm.DelegatedProofOfStake) with { Nodes = 12 };
        var poet = Default(ConsensusAlgorithm.ProofOfElapsedTime) with { Nodes = 8 };
        var compromised = poet with { Byzantine = 1, Behavior = "fastTimer" };
        var fastBlocks = pow with { LatencyMs = 250, BlockMs = 500 };
        var attack = pow with { Nodes = 6, LatencyMs = 80, Seed = 12, Rounds = 80, Byzantine = 1, Behavior = "privateChain" };

        return
        [
            new("pbft-equivocate", "Two lying replicas",
                "Two of seven replicas lie, as many as f = 2 allows, and one of them is the primary: every round it proposes two different blocks. Honest replicas still commit only one, so safety violations stay at zero. The lies cost extra messages.",
                pbft with { Seed = 1, Byzantine = 2, Behavior = "equivocate" }),
            new("pbft-beyond-f", "One liar too many",
                "Lab mode lets two of four replicas lie, one more than f = 1. A lying primary proposes two blocks, the liars vote for both, and honest replicas commit different blocks: a safety violation.",
                pbft with { Nodes = 4, Byzantine = 2, Behavior = "equivocate", LabMode = true }),
            new("pbft-impatient", "An impatient view timer",
                "The view timer fires before a commit can arrive, so healthy replicas replace a working primary. Count the view changes and the extra messages per block.",
                pbft.WithPolicy("viewTimeoutMs", 100)),
            new("pow-fast-blocks", "Blocks faster than the network",
                "Blocks are found almost as fast as they spread, so miners build on stale tips. Compare the orphans and reorgs with the same network at a 2 s interval.",
                fastBlocks, fastBlocks with { BlockMs = 2000 }),
            new("pow-majority", "A 55 % attacker",
                "With most of the hash power, the attacker's secret chain overtakes the honest chain. Blocks that had three confirmations are reverted: settled was not final.",
                attack with { AttackerPercent = 55 }),
            new("pow-minority", "A 25 % attacker",
                "With a quarter of the hash power the secret chain usually falls behind, and on this seed no block with three confirmations is reverted. Try seed 2: a lucky attacker reverts settled blocks, because settled is only probably final.",
                attack with { AttackerPercent = 25 }),
            new("pos-double-sign", "A double-signing validator",
                "When the cheater proposes, it signs two blocks for one slot. The two signatures prove it: its stake is slashed and it is ejected.",
                pos with { Byzantine = 1, Behavior = "equivocate" }),
            new("pos-offline-third", "A third of the stake offline",
                "Blocks keep coming while three of seven validators are down. They hold more than a third of the stake, so no epoch can be justified, and finality waits until they recover.",
                pos with { Fault = "crash-f1" }),
            new("pos-short-epochs", "Shorter epochs",
                "A block is final after two justified epochs. With two slots per epoch instead of four, blocks become final in about half the time.",
                pos.WithPolicy("slotsPerEpoch", 2)),
            new("dpos-skip", "A producer that skips its turns",
                "Each missed turn costs the producer its voters' trust, and the next election votes it out.",
                dpos with { Byzantine = 1, Behavior = "skip" }),
            new("dpos-double-sign", "A double-signing producer",
                "Two blocks for one turn split the network for a moment. Voters lose all trust in the producer, and the next election removes it.",
                dpos with { Byzantine = 1, Behavior = "doubleSign" }),
            new("dpos-few-producers", "Three producers",
                "Only three of twelve nodes ever make a block, so production concentrates and the leader Gini rises. Blocks also become irreversible sooner: fewer producers have to build on them.",
                dpos.WithPolicy("witnessCount", 3)),
            new("poet-compromised", "A compromised enclave",
                "The tampered validator waits a fraction of an honest wait and wins far too often, until the z-test flags it.",
                compromised),
            new("poet-subtle", "A subtle cheater",
                "Waiting half as long only doubles the cheater's share of blocks. That stays inside the z-test's threshold, so it is never flagged.",
                compromised.WithPolicy("cheatFactor", 0.5))
        ];
    }

    private static bool TryAdversary(string part, ConsensusAlgorithm protocol, int nodes,
        out int byzantine, out string? behavior, out int? share)
    {
        byzantine = 0;
        behavior = null;
        share = null;
        var pieces = part.Split('-');
        if (pieces.Length > 3 || !ComparisonSetup.Number(pieces[0], 'y', 0, nodes - 1, out byzantine)) return false;
        if (byzantine == 0) return pieces.Length == 1;

        var definition = SimulationFactory.CreateProtocol(protocol);
        behavior = pieces.Length > 1 ? pieces[1] : definition.DefaultByzantineBehavior;
        if (!definition.ByzantineBehaviors.Contains(behavior)) return false;
        if (pieces.Length < 3) return true;
        if (protocol != ConsensusAlgorithm.ProofOfWork
            || !int.TryParse(pieces[2], NumberStyles.None, CultureInfo.InvariantCulture, out var percent) || percent is < 5 or > 90)
            return false;
        share = percent;
        return true;
    }

    private static bool TryPolicies(string part, SortedDictionary<string, double> policies)
    {
        foreach (var pair in part.Split(','))
        {
            var at = pair.IndexOf('=');
            if (at < 1 || !pair[..at].All(char.IsAsciiLetter)
                || !double.TryParse(pair.AsSpan(at + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || !double.IsFinite(value) || !policies.TryAdd(pair[..at], value))
                return false;
        }
        return policies.Count > 0;
    }

    private static string Format(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}

public sealed record BenchRun(TraceHeader Header, List<RoundTrace> Rounds, IReadOnlyDictionary<string, object> Metrics)
{
    public double? Metric(string key) =>
        Metrics.TryGetValue(key, out var value) ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : null;
}
