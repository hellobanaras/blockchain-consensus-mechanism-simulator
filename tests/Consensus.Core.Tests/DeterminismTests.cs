using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Consensus.Core.Enums;
using Consensus.Core.Models;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Tests;

public class DeterminismTests
{
    public static TheoryData<ConsensusAlgorithm> Protocols => new(Runs.All);

    public static readonly Dictionary<string, Func<CreateSimulationRequest>> GoldenScenarios = new()
    {
        ["pbft-honest"] = () => Runs.Request(Runs.Pbft),
        ["pbft-primary-crash"] = () => Runs.Request(Runs.Pbft,
            faults: [new FaultCommand { Type = FaultTypes.Crash, Target = "leader", AtRound = 3 }]),
        ["pbft-equivocating-primary"] = () => Runs.Request(Runs.Pbft, byzantine: 1, behavior: "equivocate",
            config: new Dictionary<string, object> { ["byzantineNodes"] = new[] { 0 } }),
        ["pow-honest"] = () => Runs.Request(Runs.Pow),
        ["pow-private-chain"] = () => Runs.Request(Runs.Pow, byzantine: 1,
            config: new Dictionary<string, object> { ["attackerHashShare"] = 0.45 }),
        ["pos-honest"] = () => Runs.Request(Runs.Pos, nodes: 8),
        ["pos-equivocator"] = () => Runs.Request(Runs.Pos, nodes: 8, byzantine: 1),
        ["dpos-honest"] = () => Runs.Request(Runs.Dpos, nodes: 12),
        ["dpos-skipping-witnesses"] = () => Runs.Request(Runs.Dpos, nodes: 12, byzantine: 2),
        ["poet-honest"] = () => Runs.Request(Runs.Poet),
        ["poet-fast-timer"] = () => Runs.Request(Runs.Poet, byzantine: 1, rounds: 40),
        ["partition-and-heal"] = () => Runs.Request(Runs.Pow, rounds: 16,
            faults:
            [
                new FaultCommand { Type = FaultTypes.Partition, AtRound = 4 },
                new FaultCommand { Type = FaultTypes.Heal, AtRound = 10 }
            ])
    };

    [Theory]
    [MemberData(nameof(Protocols))]
    public void SameSeedProducesIdenticalTraces(ConsensusAlgorithm algorithm)
    {
        var first = Serialize(Runs.Request(algorithm, nodes: 8, byzantine: 1));
        var second = Serialize(Runs.Request(algorithm, nodes: 8, byzantine: 1));
        Assert.Equal(first, second);
    }

    [Theory]
    [MemberData(nameof(Protocols))]
    public void DifferentSeedsProduceDifferentTraces(ConsensusAlgorithm algorithm)
    {
        Assert.NotEqual(Serialize(Runs.Request(algorithm, seed: 1)), Serialize(Runs.Request(algorithm, seed: 2)));
    }

    [Fact]
    public void GoldenTracesMatch()
    {
        var path = GoldenPath();
        var actual = GoldenScenarios.ToDictionary(kv => kv.Key, kv => Summarize(kv.Value()));

        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1" || !File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(actual, new JsonSerializerOptions { WriteIndented = true }) + "\n");
            if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1") return;
        }

        var expected = JsonSerializer.Deserialize<Dictionary<string, GoldenEntry>>(File.ReadAllText(path))!;
        foreach (var (name, entry) in actual)
        {
            Assert.True(expected.TryGetValue(name, out var golden), $"No golden entry for '{name}'. Run with UPDATE_GOLDEN=1.");
            Assert.True(golden == entry,
                $"Trace for '{name}' changed: expected {golden}, got {entry}. If the change is intended, run the tests with UPDATE_GOLDEN=1 and commit Golden/traces.json.");
        }
    }

    private static string Serialize(CreateSimulationRequest request)
    {
        var (engine, traces) = Runs.Run(request);
        var sb = new StringBuilder(TraceJson.Serialize(engine.Header));
        foreach (var trace in traces) sb.Append('\n').Append(TraceJson.Serialize(trace));
        return sb.ToString();
    }

    private static GoldenEntry Summarize(CreateSimulationRequest request)
    {
        var text = Serialize(request);
        var (engine, traces) = Runs.Run(request);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        return new GoldenEntry(
            digest,
            traces.Count,
            (int)Runs.Metric(engine, "blocks"),
            traces.Sum(t => t.Outcome.Messages),
            traces.Sum(t => t.Events.Count));
    }

    private static string GoldenPath([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "Golden", "traces.json");

    public sealed record GoldenEntry(string Sha256, int Rounds, int Blocks, int Messages, int Events);
}
