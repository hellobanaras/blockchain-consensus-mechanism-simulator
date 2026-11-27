using System.Text.Json;
using Consensus.Core.Models;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Simulation.Teaching;

/// <summary>
/// A guided exercise on a real run, authored as JSON (Consensus.Web/wwwroot/labs). The learner
/// walks the steps while the run plays in the theatre; checkpoints pause it on the moment
/// that proves the point.
/// </summary>
public sealed record LabDefinition
{
    public static readonly string[] StepTypes = ["narrate", "predict", "act", "checkpoint", "quiz"];

    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public string Id { get; init; } = string.Empty;
    public int Order { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Protocol { get; init; } = string.Empty;
    public string Level { get; init; } = "Beginner";
    public int Minutes { get; init; }
    public string Summary { get; init; } = string.Empty;
    public string? Learn { get; init; }
    public List<string> Objectives { get; init; } = [];
    public LabRun Run { get; init; } = new();
    public List<LabStep> Steps { get; init; } = [];

    public static LabDefinition Parse(string json) =>
        JsonSerializer.Deserialize<LabDefinition>(json, Json) ?? throw new InvalidDataException("Empty lab definition");

    public IEnumerable<string> Validate()
    {
        if (string.IsNullOrWhiteSpace(Id)) yield return "id is required";
        if (string.IsNullOrWhiteSpace(Title)) yield return "title is required";
        if (Steps.Count == 0) yield return "a lab needs at least one step";
        if (!SimulationFactory.TryParseAlgorithm(Run.Algorithm, out _))
        {
            yield return $"run.algorithm '{Run.Algorithm}' is not a supported protocol";
            yield break;
        }
        foreach (var error in Run.ToRequest(Title).Validate()) yield return $"run: {error}";

        var seen = new HashSet<string>();
        var predictions = new HashSet<string>();
        foreach (var step in Steps)
        {
            var where = $"step '{step.Id}'";
            if (string.IsNullOrWhiteSpace(step.Id) || !seen.Add(step.Id)) yield return $"{where}: ids must be present and unique";
            if (!StepTypes.Contains(step.Type)) yield return $"{where}: unknown type '{step.Type}'";
            if (step.Type is "predict" or "quiz" && (step.Options.Count < 2 || step.Answer is not { } answer || answer < 0 || answer >= step.Options.Count))
                yield return $"{where}: needs two or more options and an answer index among them";
            if (step.Type == "act" && step.Fault == null && step.Policy == null) yield return $"{where}: an act step needs a fault or a policy";
            if (step.Type == "checkpoint" && step.Watch == null) yield return $"{where}: a checkpoint needs a watch spec";
            if (step.Reveal != null && !predictions.Contains(step.Reveal)) yield return $"{where}: reveal '{step.Reveal}' is not an earlier predict step";
            if (step.WaitFor is { Kind: { } kind } && !Enum.TryParse<TraceKind>(kind, out _)) yield return $"{where}: unknown event kind '{kind}'";
            if (step.Type == "predict") predictions.Add(step.Id);
        }
    }
}

public sealed record LabRun
{
    public string Algorithm { get; init; } = string.Empty;
    public int Nodes { get; init; } = 7;
    public int Byzantine { get; init; }
    public int Seed { get; init; } = 42;
    public int LatencyMs { get; init; } = 50;
    public int BlockMs { get; init; } = 1000;
    public int Rounds { get; init; } = 60;
    public bool LabMode { get; init; }
    public Dictionary<string, JsonElement> Config { get; init; } = new();
    public List<FaultCommand> Faults { get; init; } = [];

    public CreateSimulationRequest ToRequest(string name)
    {
        SimulationFactory.TryParseAlgorithm(Algorithm, out var algorithm);
        return new CreateSimulationRequest
        {
            Name = name,
            Algorithm = algorithm,
            NodeCount = Nodes,
            ByzantineNodeCount = Byzantine,
            NetworkTopology = Enums.NetworkTopologyType.FullMesh,
            BlockTimeMs = BlockMs,
            TransactionsPerBlock = 10,
            NetworkLatencyMs = LatencyMs,
            RandomSeed = Seed,
            MaxRounds = Rounds,
            LabMode = LabMode,
            Faults = Faults.ToList(),
            AlgorithmConfiguration = Config.ToDictionary(kv => kv.Key, kv => (object)kv.Value)
        };
    }
}

public sealed record LabPolicy(string Key, double Value);

public sealed record LabStep
{
    public string Id { get; init; } = string.Empty;

    /// <summary>narrate, predict, act, checkpoint or quiz.</summary>
    public string Type { get; init; } = "narrate";

    public string Title { get; init; } = string.Empty;
    public string? Body { get; init; }

    /// <summary>narrate: play until this event, then pause.</summary>
    public TraceSpec? PlayUntil { get; init; }

    /// <summary>predict and quiz.</summary>
    public List<string> Options { get; init; } = [];
    public int? Answer { get; init; }

    /// <summary>Shown once a checkpoint fires or a quiz is answered; {round}, {node}, {why} and {d.key} are filled from the moment.</summary>
    public string? Explain { get; init; }

    /// <summary>act: the button label and what it does.</summary>
    public string? Button { get; init; }
    public FaultCommand? Fault { get; init; }
    public LabPolicy? Policy { get; init; }
    public TraceSpec? Await { get; init; }

    /// <summary>checkpoint: play until this event, then pause and explain.</summary>
    public TraceSpec? Watch { get; init; }

    /// <summary>checkpoint: id of the predict step whose answer this moment settles.</summary>
    public string? Reveal { get; init; }

    /// <summary>When set, the coach shows a button to this route (e.g. opening Compare after the quiz).</summary>
    public string? Href { get; init; }

    /// <summary>The event the step waits for before the lab moves on, if any.</summary>
    public TraceSpec? WaitFor => Type switch
    {
        "narrate" => PlayUntil,
        "checkpoint" => Watch,
        "act" => Await ?? new TraceSpec { Kind = Fault != null ? nameof(TraceKind.FaultApplied) : nameof(TraceKind.PolicyChanged) },
        _ => null
    };
}

/// <summary>
/// Declarative event match, mirrored by <c>matches()</c> in wwwroot/js/theatre/model.js, which
/// is what runs live. Data and outcome values are literals or one of {nonEmpty}, {gte}, {lte}.
/// </summary>
public sealed record TraceSpec
{
    public string? Kind { get; init; }
    public long? MinRound { get; init; }
    public int? Node { get; init; }
    public string? Phase { get; init; }
    public Dictionary<string, JsonElement>? Data { get; init; }
    public Dictionary<string, JsonElement>? Outcome { get; init; }

    public bool Matches(TraceEvent e, RoundTrace round)
    {
        if (Kind != null && e.Kind.ToString() != Kind) return false;
        if (MinRound is { } min && round.Round < min) return false;
        if (Node is { } node && e.Node != node) return false;
        if (Phase != null && e.Phase != Phase) return false;
        foreach (var (key, want) in Data ?? [])
        {
            JsonElement? value = e.Data != null && e.Data.TryGetValue(key, out var v) ? JsonSerializer.SerializeToElement(v) : null;
            if (!Test(value, want)) return false;
        }
        if (Outcome is { Count: > 0 })
        {
            var outcome = JsonSerializer.SerializeToElement(round.Outcome);
            foreach (var (key, want) in Outcome)
                if (!Test(outcome.TryGetProperty(key, out var v) ? v : null, want)) return false;
        }
        return true;
    }

    private static bool Test(JsonElement? value, JsonElement want)
    {
        if (want.ValueKind == JsonValueKind.Object)
        {
            if (want.TryGetProperty("nonEmpty", out var nonEmpty))
            {
                var present = value switch
                {
                    { ValueKind: JsonValueKind.Array } a => a.GetArrayLength() > 0,
                    { ValueKind: JsonValueKind.String } s => s.GetString() != string.Empty,
                    { ValueKind: not JsonValueKind.Null } => true,
                    _ => false
                };
                return present == nonEmpty.GetBoolean();
            }
            if (want.TryGetProperty("gte", out var gte)) return value is { ValueKind: JsonValueKind.Number } n && n.GetDouble() >= gte.GetDouble();
            if (want.TryGetProperty("lte", out var lte)) return value is { ValueKind: JsonValueKind.Number } m && m.GetDouble() <= lte.GetDouble();
            return false;
        }
        if (value is not { } actual) return false;
        return want.ValueKind switch
        {
            JsonValueKind.Number => actual.ValueKind == JsonValueKind.Number && actual.GetDouble() == want.GetDouble(),
            JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => actual.ValueKind == want.ValueKind,
            JsonValueKind.String => actual.ValueKind == JsonValueKind.String && actual.GetString() == want.GetString(),
            _ => false
        };
    }
}
