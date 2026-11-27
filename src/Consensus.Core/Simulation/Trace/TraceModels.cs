using System.Text.Json;
using System.Text.Json.Serialization;

namespace Consensus.Core.Simulation.Trace;

public enum TraceKind
{
    RoundStart,
    RoundEnd,
    LeaderElected,
    ViewChange,
    NewView,
    Election,
    SlotMissed,
    TxArrive,
    BlockFound,
    TimerStart,
    TimerFire,
    MsgSend,
    MsgDeliver,
    MsgDrop,
    Vote,
    Prepared,
    QuorumReached,
    Commit,
    BlockAccepted,
    Fork,
    Reorg,
    Orphan,
    Finalized,
    Checkpoint,
    Equivocation,
    Slash,
    Flagged,
    SafetyViolation,
    PrivateRelease,
    FaultApplied,
    FaultCleared,
    PolicyChanged,
    Reward,
    Note
}

/// <summary>
/// One observable step of a simulated round. Times are virtual milliseconds since
/// the run started, never wall-clock, so the same seed yields the same trace.
/// </summary>
public sealed class TraceEvent
{
    [JsonPropertyName("s")] public long Seq { get; set; }
    [JsonPropertyName("t")] public double T { get; init; }
    [JsonPropertyName("k")] public TraceKind Kind { get; init; }
    [JsonPropertyName("n")] public int? Node { get; init; }
    [JsonPropertyName("to")] public int? To { get; init; }
    [JsonPropertyName("ph")] public string? Phase { get; init; }
    [JsonPropertyName("a")] public double? Arrive { get; init; }
    [JsonPropertyName("b")] public string? Block { get; init; }
    [JsonPropertyName("d")] public Dictionary<string, object>? Data { get; init; }
}

public sealed class BlockInfo
{
    [JsonPropertyName("id")] public string Id { get; init; } = string.Empty;
    [JsonPropertyName("par")] public string? Parent { get; init; }
    [JsonPropertyName("h")] public long Height { get; init; }
    [JsonPropertyName("by")] public int? By { get; init; }
    [JsonPropertyName("t")] public double T { get; init; }
    [JsonPropertyName("c")] public bool Canonical { get; init; }
    [JsonPropertyName("f")] public bool Final { get; init; }
    [JsonPropertyName("o")] public bool Orphan { get; init; }
    [JsonPropertyName("pv")] public bool Private { get; init; }
    [JsonPropertyName("tx")] public int Tx { get; init; }

    /// <summary>Was final, then lost a reorg (the probabilistic-finality double-spend).</summary>
    [JsonPropertyName("rv"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Reverted { get; init; }
}

/// <summary>State at the start of a round, so a renderer can seek without replaying history.</summary>
public sealed class RoundSnapshot
{
    [JsonPropertyName("down")] public int[] Down { get; init; } = [];
    [JsonPropertyName("byz")] public int[] Byzantine { get; init; } = [];
    [JsonPropertyName("part")] public int[][]? Partition { get; init; }
    [JsonPropertyName("heads")] public string[] Heads { get; init; } = [];
    [JsonPropertyName("chain")] public List<BlockInfo> Chain { get; init; } = new();
    [JsonPropertyName("p")] public Dictionary<string, object> Proto { get; init; } = new();
}

public sealed class RoundOutcome
{
    [JsonPropertyName("ok")] public bool Success { get; set; }
    [JsonPropertyName("leader")] public int? Leader { get; set; }
    [JsonPropertyName("block")] public string? Block { get; set; }
    [JsonPropertyName("why")] public string? Reason { get; set; }
    [JsonPropertyName("msgs")] public int Messages { get; set; }
    [JsonPropertyName("lat")] public double CommitLatencyMs { get; set; }
    [JsonPropertyName("blocks")] public int BlocksProduced { get; set; }
}

public sealed class RoundTrace
{
    [JsonPropertyName("r")] public long Round { get; init; }
    [JsonPropertyName("t0")] public double StartT { get; init; }
    [JsonPropertyName("t1")] public double EndT { get; set; }
    [JsonPropertyName("snap")] public RoundSnapshot Snapshot { get; init; } = new();
    [JsonPropertyName("ev")] public List<TraceEvent> Events { get; init; } = new();
    [JsonPropertyName("out")] public RoundOutcome Outcome { get; init; } = new();

    /// <summary>Playback time warp: [fromT, toT, virtual ms per wall ms] covering the round.</summary>
    [JsonPropertyName("pace")] public List<double[]>? Pace { get; set; }
}

public sealed class HeaderNode
{
    public int I { get; init; }
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public double X { get; init; }
    public double Y { get; init; }
    public double Power { get; init; }
    public double Stake { get; init; }
    public bool Byz { get; init; }
    public string Behavior { get; init; } = "honest";
}

public sealed class PolicyDescriptor
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public double Min { get; init; }
    public double Max { get; init; }
    public double Step { get; init; } = 1;
    public double Value { get; set; }
    public string Unit { get; init; } = string.Empty;
    public string Help { get; init; } = string.Empty;

    public PolicyDescriptor Clone() => (PolicyDescriptor)MemberwiseClone();
}

/// <summary>Everything static about a run that the theatre needs before the first round.</summary>
public sealed class TraceHeader
{
    public int Version { get; init; } = 1;
    public string Protocol { get; init; } = string.Empty;
    public string Algorithm { get; init; } = string.Empty;
    public int Seed { get; init; }
    public string Topology { get; init; } = string.Empty;
    public double LatencyMs { get; init; }
    public double BlockTimeMs { get; init; }
    public bool LabMode { get; init; }
    public List<HeaderNode> Nodes { get; init; } = new();
    public List<double[]> Links { get; init; } = new();
    public List<PolicyDescriptor> Policies { get; init; } = new();
    public Dictionary<string, object> Proto { get; init; } = new();
}

public sealed record ClockState(
    long Round,
    double T,
    double Rate,
    bool Paused,
    double UserRate,
    bool AutoPace,
    double SegmentEnd,
    bool Batch);

public static class TraceJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    public static double R(double value) => Math.Round(value, 1, MidpointRounding.AwayFromZero);
}
