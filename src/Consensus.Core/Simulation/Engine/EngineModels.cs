using System.Text.Json;
using Consensus.Core.Enums;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Simulation.Engine;

public sealed class SimNode
{
    public int Index { get; init; }
    public Guid Id { get; set; }
    public string Name { get; init; } = string.Empty;
    public double Power { get; set; }
    public double Stake { get; set; }
    public double InitialStake { get; set; }
    public bool Byzantine { get; set; }
    public string Behavior { get; set; } = "honest";
    public bool Down { get; set; }
    public bool Slashed { get; set; }
    public bool Flagged { get; set; }
    public int BlocksProduced { get; set; }
    public int MissedSlots { get; set; }
}

/// <summary>A fault applied live by an operator or scheduled up front (EXPERIMENT_PROTOCOL S5 shape).</summary>
public sealed record FaultCommand
{
    public string Type { get; init; } = "Crash";
    public int[]? Nodes { get; init; }
    public string? Target { get; init; }
    public double? AffectedNodeFraction { get; init; }
    public double? LatencyScale { get; init; }
    public string? Behavior { get; init; }
    public double? TriggerAtSeconds { get; init; }
    public long? AtRound { get; init; }
    public double? DurationSeconds { get; init; }
    public string Recovery { get; init; } = "automatic";
}

public static class FaultTypes
{
    public const string Crash = "Crash";
    public const string Recover = "Recover";
    public const string Partition = "NetworkPartition";
    public const string Heal = "Heal";
    public const string Latency = "Latency";
    public const string Byzantine = "Byzantine";
    public const string Honest = "Honest";
    public const string ClearAll = "ClearAll";

    public static readonly string[] All = [Crash, Recover, Partition, Heal, Latency, Byzantine, Honest, ClearAll];
}

public sealed class EngineConfig
{
    public ConsensusAlgorithm Algorithm { get; init; }
    public int NodeCount { get; init; } = 7;
    public int ByzantineCount { get; init; }
    public string? ByzantineBehavior { get; init; }
    public int[]? ByzantineNodes { get; init; }
    public int Seed { get; init; }
    public NetworkTopologyType Topology { get; init; } = NetworkTopologyType.FullMesh;
    public double LatencyMs { get; init; } = 50;
    public double Jitter { get; init; } = 0.1;
    public double BlockTimeMs { get; init; } = 2000;
    public int TxPerBlock { get; init; } = 10;
    public int MaxRounds { get; init; } = 100;
    public bool LabMode { get; init; }
    public double? AttackerShare { get; init; }
    public Dictionary<string, double> Policies { get; init; } = new();
    public List<FaultCommand> FaultSchedule { get; init; } = new();
    public string? PayloadMode { get; init; }
    public int FlParticipants { get; init; } = 10;

    /// <summary>
    /// Reads well-known keys from a free-form configuration dictionary (values may be
    /// boxed primitives or <see cref="JsonElement"/> when they came through the API).
    /// Unknown numeric keys become initial policy values.
    /// </summary>
    public static (Dictionary<string, double> Policies, string? Behavior, double? AttackerShare, int[]? ByzNodes)
        ParseAlgorithmConfiguration(Dictionary<string, object>? config)
    {
        var policies = new Dictionary<string, double>();
        string? behavior = null;
        double? attacker = null;
        int[]? byzNodes = null;
        if (config == null) return (policies, behavior, attacker, byzNodes);

        foreach (var (key, value) in config)
        {
            switch (key)
            {
                case "byzantineBehavior":
                    behavior = AsString(value);
                    break;
                case "attackerHashShare":
                case "attackerShare":
                    attacker = AsDouble(value);
                    break;
                case "byzantineNodes":
                    byzNodes = AsIntArray(value);
                    break;
                default:
                    var d = AsDouble(value);
                    if (d.HasValue) policies[key] = d.Value;
                    break;
            }
        }
        return (policies, behavior, attacker, byzNodes);
    }

    public static double? AsDouble(object? value) => value switch
    {
        null => null,
        double d => d,
        float f => f,
        int i => i,
        long l => l,
        decimal m => (double)m,
        bool b => b ? 1 : 0,
        JsonElement { ValueKind: JsonValueKind.Number } je => je.GetDouble(),
        JsonElement { ValueKind: JsonValueKind.True } => 1,
        JsonElement { ValueKind: JsonValueKind.False } => 0,
        JsonElement { ValueKind: JsonValueKind.String } js when double.TryParse(js.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p) => p,
        string s when double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p2) => p2,
        _ => null
    };

    private static string? AsString(object? value) => value switch
    {
        null => null,
        string s => s,
        JsonElement { ValueKind: JsonValueKind.String } je => je.GetString(),
        _ => value.ToString()
    };

    private static int[]? AsIntArray(object? value) => value switch
    {
        int[] a => a,
        IEnumerable<int> e => e.ToArray(),
        JsonElement { ValueKind: JsonValueKind.Array } je => je.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetInt32()).ToArray(),
        _ => null
    };
}

/// <summary>Live-tunable protocol rules. Changes apply from the next round.</summary>
public sealed class PolicySet
{
    private readonly Dictionary<string, PolicyDescriptor> _items = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();

    public PolicySet(IEnumerable<PolicyDescriptor> defaults, IReadOnlyDictionary<string, double> overrides)
    {
        foreach (var d in defaults)
        {
            var copy = d.Clone();
            if (overrides.TryGetValue(d.Key, out var v) && double.IsFinite(v)) copy.Value = Math.Clamp(v, d.Min, d.Max);
            _items[d.Key] = copy;
            _order.Add(d.Key);
        }
    }

    public double this[string key] => _items.TryGetValue(key, out var d) ? d.Value : 0;

    public bool Contains(string key) => _items.ContainsKey(key);

    public bool TrySet(string key, double value, out double applied)
    {
        applied = 0;
        if (!double.IsFinite(value) || !_items.TryGetValue(key, out var d)) return false;
        d.Value = Math.Clamp(value, d.Min, d.Max);
        applied = d.Value;
        return true;
    }

    public List<PolicyDescriptor> Describe() => _order.Select(k => _items[k].Clone()).ToList();
}

public sealed class EngineMetrics
{
    public int Rounds { get; set; }
    public int SuccessfulRounds { get; set; }
    public int BlocksProduced { get; set; }
    public int Orphans { get; set; }
    public int Reorgs { get; set; }
    public List<int> ReorgDepths { get; } = new();
    public long Messages { get; set; }
    public List<double> CommitLatencies { get; } = new();
    public List<double> FinalityLags { get; } = new();
    public int ViewChanges { get; set; }
    public int SlotsMissed { get; set; }
    public int Slashes { get; set; }
    public int Equivocations { get; set; }
    public int SafetyViolations { get; set; }
    public int SettledReverted { get; set; }
    public int Elections { get; set; }
    public int FaultsApplied { get; set; }
    public int PrivateReleases { get; set; }
    public double WorkHashes { get; set; }
    public Dictionary<int, int> LeaderCounts { get; } = new();
    public long? CheaterFlaggedRound { get; set; }
    public long? FaultyWitnessRemovedRound { get; set; }
    public int FlRounds { get; set; }
    public double FlRoundMsSum { get; set; }
    public int FlParticipants { get; set; }
}

/// <summary>
/// Collects trace events for the current round. Sequence numbers are reassigned in
/// time order when the round closes so the client can binary-search by time.
/// </summary>
public sealed class TraceRecorder
{
    private List<TraceEvent> _events = new();
    private long _seq;

    public IReadOnlyList<TraceEvent> Events => _events;

    public void Begin(List<TraceEvent> sink) => _events = sink;

    public TraceEvent Emit(TraceKind kind, double t, int? node = null, int? to = null, string? phase = null,
        double? arrive = null, string? block = null, Dictionary<string, object>? data = null)
    {
        var e = new TraceEvent
        {
            Seq = _seq++,
            T = TraceJson.R(t),
            Kind = kind,
            Node = node,
            To = to,
            Phase = phase,
            Arrive = arrive.HasValue ? TraceJson.R(arrive.Value) : null,
            Block = block,
            Data = data
        };
        _events.Add(e);
        return e;
    }

    public long Close(long firstSeq)
    {
        _events.Sort((a, b) => a.T != b.T ? a.T.CompareTo(b.T) : a.Seq.CompareTo(b.Seq));
        var seq = firstSeq;
        foreach (var e in _events) e.Seq = seq++;
        return seq;
    }
}
