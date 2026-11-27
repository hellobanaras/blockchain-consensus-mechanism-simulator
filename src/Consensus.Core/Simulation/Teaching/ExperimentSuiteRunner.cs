using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Consensus.Core.Analytics;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Enums;
using Consensus.Core.Models;
using Consensus.Core.Simulation;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Simulation.Teaching;

public sealed record SuiteRunResult(string RunId, string Protocol, int Repetition, int Seed, Dictionary<string, object> Metrics,
    JsonElement Configuration, string TraceSha256);

public static class ExperimentSuiteRunner
{
    private static readonly string[] SummaryColumns =
    [
        "suiteId", "runId", "protocol", "repetitions", "seedMean",
        "successRateMean", "throughputTpsMean", "finalityLagP95Mean", "messagesPerBlockMean",
        "commitLatencyP95Mean", "orphanRateMean", "consensusRoundCadenceMsMean", "declaredFlParticipantsMean"
    ];

    public static IReadOnlyList<SuiteRunResult> ExecuteFile(string jsonPath, int? repetitionOverride = null)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var root = doc.RootElement.GetProperty("experimentSuite");
        var suiteId = root.GetProperty("id").GetString() ?? Path.GetFileNameWithoutExtension(jsonPath);
        var reps = repetitionOverride ?? root.GetProperty("repetitions").GetInt32();
        if (reps < 1) throw new ArgumentOutOfRangeException(nameof(repetitionOverride), "Repetitions must be positive.");
        var baseSeed = root.GetProperty("randomSeed").GetInt32();
        JsonElement? baseSim = root.TryGetProperty("baseSimulation", out var bs) ? bs : null;

        var results = new List<SuiteRunResult>();
        foreach (var run in root.GetProperty("runs").EnumerateArray())
        {
            var runId = run.GetProperty("runId").GetString() ?? "run";
            var protocolName = run.GetProperty("protocol").GetString() ?? "";
            if (!SimulationFactory.TryParseAlgorithm(protocolName, out var algorithm))
                throw new InvalidOperationException($"Unknown protocol '{protocolName}' in {runId}");

            for (var rep = 0; rep < reps; rep++)
            {
                var seed = baseSeed + rep;
                var request = BuildRequest(run, baseSim, algorithm, suiteId, runId, seed);
                var engine = SimulationFactory.CreateEngine(request, seed);
                var measurement = Measure(engine, request);
                var metrics = engine.GetMetrics();
                if (Convert.ToInt32(metrics["finalizedHeight"], CultureInfo.InvariantCulture) == 0)
                {
                    metrics.Remove("finalityLagP50");
                    metrics.Remove("finalityLagP95");
                }
                if (Convert.ToInt32(metrics["successfulRounds"], CultureInfo.InvariantCulture) == 0)
                    foreach (var key in new[] { "commitLatencyP50", "commitLatencyP95", "commitLatencyP99" }) metrics.Remove(key);
                if (Convert.ToInt32(metrics["blocks"], CultureInfo.InvariantCulture) == 0)
                {
                    metrics.Remove("avgBlockTimeMs");
                    metrics.Remove("messagesPerBlock");
                }
                if (metrics.Remove("flRoundMs", out var cadence)) metrics["consensusRoundCadenceMs"] = cadence;
                if (metrics.Remove("flParticipants", out var participants)) metrics["declaredFlParticipants"] = participants;
                if (metrics.Remove("flRounds", out var samples)) metrics["consensusCadenceSamples"] = samples;
                foreach (var pair in measurement.Metrics) metrics.Add(pair.Key, pair.Value);
                var traceHash = measurement.Hash;
                results.Add(new SuiteRunResult(runId, protocolName, rep + 1, request.RandomSeed ?? seed, metrics,
                    JsonSerializer.SerializeToElement(new { request, effective = engine.Context.Config, policies = engine.DescribePolicies() }), traceHash));
            }
        }

        return results;
    }

    private static (string Hash, Dictionary<string, object> Metrics) Measure(SimulationEngine engine, CreateSimulationRequest request)
    {
        var policies = engine.DescribePolicies().ToDictionary(p => p.Key);
        foreach (var (key, value) in request.AlgorithmConfiguration ?? [])
        {
            if (key is "seed" or "byzantineBehavior" or "payloadMode" or "participantCount") continue;
            if (!policies.TryGetValue(key, out var policy) || EngineConfig.AsDouble(value) != policy.Value)
                throw new InvalidDataException($"Unsupported or out-of-range suite policy {key} for {request.Name}");
        }

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("["u8);
        var starts = new Dictionary<long, double>();
        var metrics = new Dictionary<string, object>();
        double? onset = null, heal = null;
        int isolatedRounds = 0, isolatedSuccesses = 0;
        while (!engine.Finished)
        {
            var trace = engine.PlanNextRound();
            trace.Pace = Pacer.Compute(trace, engine.Header.LatencyMs, autoPace: true);
            if (starts.Count > 0) hash.AppendData(","u8);
            hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(trace, TraceJson.Options));
            starts.Add(trace.Round, trace.StartT);
            foreach (var ev in trace.Events)
            {
                if (ev.Kind == TraceKind.FaultApplied && Equals(ev.Data?["type"], FaultTypes.Partition)) onset = ev.T;
                if (ev.Kind == TraceKind.FaultCleared && Equals(ev.Data?["type"], FaultTypes.Heal)) heal = ev.T;
            }
            if (onset.HasValue && !heal.HasValue)
            {
                isolatedRounds++;
                if (trace.Outcome.Success) isolatedSuccesses++;
            }
            if (heal.HasValue && trace.Outcome.Success)
                metrics.TryAdd("healToFirstSuccessfulRoundEndMs", trace.EndT - heal.Value);
        }
        hash.AppendData("]"u8);
        if (request.Faults?.Any(f => f.Type == FaultTypes.Partition) == true)
        {
            if (!onset.HasValue || !heal.HasValue || isolatedRounds == 0)
                throw new InvalidDataException("Partition and healing must both occur during the observation window");
            metrics["partitionStartMs"] = onset.Value;
            metrics["partitionHealMs"] = heal.Value;
            metrics["partitionRounds"] = isolatedRounds;
            metrics["partitionSuccessfulRounds"] = isolatedSuccesses;
        }
        var canonical = engine.Context.Chain.PathToGenesis(engine.Context.Chain.Head.Hash).Where(b => b.Height > 0).ToList();
        var counts = new int[engine.Header.Nodes.Count];
        foreach (var block in canonical)
            if (block.Proposer is { } proposer) counts[proposer]++;
        var average = counts.Average();
        metrics["proposerCountVarianceAllNodes"] = counts.Average(n => (n-average)*(n-average));
        metrics["activeProposers"] = counts.Count(n => n > 0);
        var settled = canonical
            .Where(b => b.Round > 0 && b.Final && b.FinalizedT.HasValue)
            .Select(b => b.FinalizedT!.Value - starts[b.Round]).ToList();
        metrics["settledObservations"] = settled.Count;
        if (settled.Count > 0)
            metrics["roundStartToSettlementP95Ms"] = FairnessMetrics.Percentile(settled, 95);
        return (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), metrics);
    }

    public static void WriteSummary(string jsonPath, string outputDirectory, int? repetitionOverride = null)
    {
        Directory.CreateDirectory(outputDirectory);
        var results = ExecuteFile(jsonPath, repetitionOverride);
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var suiteId = doc.RootElement.GetProperty("experimentSuite").GetProperty("id").GetString() ?? "suite";

        var grouped = results.GroupBy(r => r.RunId);
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', SummaryColumns));
        foreach (var g in grouped.OrderBy(x => x.Key))
        {
            var first = g.First();
            var seeds = g.Select(x => (double)x.Seed).ToList();
            sb.AppendLine(string.Join(',', new[]
            {
                Csv(suiteId),
                Csv(g.Key),
                Csv(first.Protocol),
                g.Count().ToString(CultureInfo.InvariantCulture),
                F(Mean(seeds)),
                F(MeanD(g, "successRate")),
                F(MeanD(g, "throughputTps")),
                F(MeanD(g, "finalityLagP95")),
                F(MeanD(g, "messagesPerBlock")),
                F(MeanD(g, "commitLatencyP95")),
                F(MeanD(g, "orphanRate")),
                F(MeanD(g, "consensusRoundCadenceMs")),
                F(MeanD(g, "declaredFlParticipants"))
            }));
        }

        File.WriteAllText(Path.Combine(outputDirectory, "summary.csv"), sb.ToString());
        WriteEvidence(jsonPath, outputDirectory, results);
        WriteEnvironment(outputDirectory);
    }

    public static void WriteEnvironment(string outputDirectory)
    {
        var env = new
        {
            engineVersion = SimulationFactory.EngineVersion,
            framework = RuntimeInformation.FrameworkDescription,
            os = RuntimeInformation.OSDescription,
            arch = RuntimeInformation.OSArchitecture.ToString(),
            logicalProcessors = Environment.ProcessorCount,
            utc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture)
        };
        File.WriteAllText(Path.Combine(outputDirectory, "environment.json"),
            JsonSerializer.Serialize(env, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static CreateSimulationRequest BuildRequest(
        JsonElement run, JsonElement? baseSim, ConsensusAlgorithm algorithm, string suiteId, string runId, int seed)
    {
        var sim = run.GetProperty("simulation");
        var merged = MergeSim(baseSim, sim);
        var config = ReadConfig(merged);
        if (run.TryGetProperty("payloadMode", out var pm) && pm.GetString() is { } mode && mode != "None")
            config["payloadMode"] = mode;
        if (run.TryGetProperty("payloadParameters", out var pp) && pp.TryGetProperty("participantCount", out var pc))
            config["participantCount"] = pc.GetInt32();

        var nodeCount = merged.GetProperty("nodeCount").GetInt32();
        var byz = merged.TryGetProperty("byzantineNodeCount", out var b) ? b.GetInt32() : 0;
        var duration = merged.TryGetProperty("durationSeconds", out var d) ? d.GetInt32() : 0;
        var topology = Enum.Parse<NetworkTopologyType>(merged.GetProperty("networkTopology").GetString()!, true);
        var blockMs = merged.GetProperty("blockTimeMs").GetInt32();
        var tx = merged.GetProperty("transactionsPerBlock").GetInt32();
        var latency = merged.GetProperty("networkLatencyMs").GetInt32();
        config["seed"] = seed;

        return new CreateSimulationRequest
        {
            Name = $"{suiteId}:{runId}",
            Algorithm = algorithm,
            NodeCount = nodeCount,
            ByzantineNodeCount = byz,
            DurationSeconds = duration,
            MaxRounds = merged.TryGetProperty("maxRounds", out var mr) ? mr.GetInt32() : null,
            LabMode = merged.TryGetProperty("labMode", out var lm) && lm.GetBoolean(),
            NetworkTopology = topology,
            BlockTimeMs = blockMs,
            TransactionsPerBlock = tx,
            NetworkLatencyMs = latency,
            RandomSeed = seed,
            Faults = run.TryGetProperty("faultInjection", out var fault)
                ? [fault.Deserialize<FaultCommand>(TraceJson.Options) ?? throw new InvalidDataException("Invalid fault schedule")] : [],
            AlgorithmConfiguration = config
        };
    }

    private static JsonElement MergeSim(JsonElement? baseSim, JsonElement runSim)
    {
        if (baseSim == null) return runSim;
        var dict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var p in baseSim.Value.EnumerateObject()) dict[p.Name] = p.Value;
        foreach (var p in runSim.EnumerateObject()) dict[p.Name] = p.Value;
        var json = JsonSerializer.Serialize(dict);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static Dictionary<string, object> ReadConfig(JsonElement sim)
    {
        var config = new Dictionary<string, object>(StringComparer.Ordinal);
        if (!sim.TryGetProperty("algorithmConfiguration", out var ac)) return config;
        foreach (var p in ac.EnumerateObject())
        {
            config[p.Name] = p.Value.ValueKind switch
            {
                JsonValueKind.Number when p.Value.TryGetInt64(out var l) => l,
                JsonValueKind.Number => p.Value.GetDouble(),
                JsonValueKind.String => p.Value.GetString() ?? "",
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => p.Value.GetRawText()
            };
        }
        return config;
    }

    private static void WriteEvidence(string jsonPath, string outputDirectory, IReadOnlyList<SuiteRunResult> results)
    {
        var jsonOptions = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        File.WriteAllText(Path.Combine(outputDirectory, "runs.json"), JsonSerializer.Serialize(results, jsonOptions));
        var columns = results.SelectMany(r => r.Metrics.Keys).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var raw = new StringBuilder("runId,protocol,repetition,seed,traceSha256," + string.Join(',', columns) + "\n");
        foreach (var result in results)
            raw.AppendLine(string.Join(',', new[] { Csv(result.RunId), Csv(result.Protocol), result.Repetition.ToString(CultureInfo.InvariantCulture),
                result.Seed.ToString(CultureInfo.InvariantCulture), result.TraceSha256 }.Concat(columns.Select(key =>
                result.Metrics.TryGetValue(key, out var value) ? ToDouble(value).ToString("R", CultureInfo.InvariantCulture) : ""))));
        File.WriteAllText(Path.Combine(outputDirectory, "runs.csv"), raw.ToString());

        var stats = new StringBuilder("runId,protocol,metric,n,mean,sampleSd,standardError,ci95Low,ci95High\n");
        foreach (var group in results.GroupBy(r => r.RunId).OrderBy(g => g.Key, StringComparer.Ordinal))
        foreach (var column in columns)
        {
            var values = group.Where(r => r.Metrics.ContainsKey(column)).Select(r => ToDouble(r.Metrics[column])).Where(double.IsFinite).ToArray();
            if (values.Length == 0) continue;
            var mean = values.Average();
            var sd = values.Length > 1 ? Math.Sqrt(values.Sum(x => Math.Pow(x - mean, 2)) / (values.Length - 1)) : double.NaN;
            var se = sd / Math.Sqrt(values.Length);
            var margin = StudentCritical(values.Length - 1) * se;
            stats.AppendLine(string.Join(',', new[] { Csv(group.Key), Csv(group.First().Protocol), column,
                values.Length.ToString(CultureInfo.InvariantCulture), F(mean), F(sd), F(se), F(mean - margin), F(mean + margin) }));
        }
        File.WriteAllText(Path.Combine(outputDirectory, "statistics.csv"), stats.ToString());

        var source = File.ReadAllBytes(jsonPath);
        File.WriteAllBytes(Path.Combine(outputDirectory, "suite.json"), source);
        using var doc = JsonDocument.Parse(source);
        var suite = doc.RootElement.GetProperty("experimentSuite");
        var warmup = suite.TryGetProperty("warmupRounds", out var w) ? w.GetInt32() : 0;
        var notes = new List<string>
        {
            "Each repetition uses base seed + zero-based repetition index; the exported repetition number is one-based.",
            "Metrics cover the complete run, including initial rounds. No warmup exclusion is implemented for cumulative chain/finality metrics.",
            "durationSeconds is converted to a round budget using configured block time; actual virtual elapsed time may differ by protocol.",
            "Averages of per-run p95 values are not pooled p95 values. statistics.csv reports Student-t intervals over independent seed repetitions, not individual rounds.",
            "Latency/finality and per-block metrics with no successful observation are omitted, not encoded as zero; raw counts and failed-round fractions remain recorded.",
            "The suite runner executes the explicit runs array. Scheduled partition and healing timestamps are observed at round boundaries.",
            "S7 consensusRoundCadenceMs is a consensus cadence proxy. It excludes client training, collection, transport of model updates, aggregation, and accuracy; declaredFlParticipants is configuration only.",
            "Payload fields modelUpdateSizeKb, roundsPerSimulation, aggregationStrategy, localEpochs and learningRate are not implemented by this workload. No FL performance hypothesis is established."
        };
        var manifest = new
        {
            schemaVersion = "3.0", suiteId = suite.GetProperty("id").GetString(), engineVersion = SimulationFactory.EngineVersion,
            suiteSha256 = Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant(), coreSourceSha256 = CoreSourceHash(jsonPath),
            runCount = results.Count, configurations = results.Select(r => r.RunId).Distinct().Count(),
            repetitionsByConfiguration = results.GroupBy(r => r.RunId).ToDictionary(g => g.Key, g => g.Count()),
            warmup = new { requestedRounds = warmup, excludedRounds = 0, policy = "initial rounds included; no steady-state claim" },
            confidenceIntervals = "Two-sided 95% Student-t intervals for seed-level sample means; approximate critical values for df > 30.",
            artifacts = new[] { "summary.csv", "statistics.csv", "runs.csv", "runs.json", "suite.json", "environment.json" }, notes
        };
        File.WriteAllText(Path.Combine(outputDirectory, "manifest.json"), JsonSerializer.Serialize(manifest, jsonOptions));
    }

    private static string? CoreSourceHash(string suitePath)
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(suitePath))!);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "BlockchainConsensusSimulator.sln"))) directory = directory.Parent;
        if (directory == null) return null;
        var core = Path.Combine(directory.FullName, "src", "Consensus.Core");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var path in Directory.EnumerateFiles(core, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .OrderBy(p => Path.GetRelativePath(core, p), StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(core, path).Replace('\\', '/') + "\n"));
            hash.AppendData(File.ReadAllBytes(path));
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static double StudentCritical(int df)
    {
        double[] critical = [double.NaN, 12.706, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262, 2.228,
            2.201, 2.179, 2.160, 2.145, 2.131, 2.120, 2.110, 2.101, 2.093, 2.086, 2.080, 2.074, 2.069, 2.064,
            2.060, 2.056, 2.052, 2.048, 2.045, 2.042];
        if (df < critical.Length) return critical[Math.Max(0, df)];
        const double z = 1.959963984540054;
        return z + (Math.Pow(z, 3) + z) / (4 * df) + (5 * Math.Pow(z, 5) + 16 * Math.Pow(z, 3) + 3 * z) / (96 * df * df);
    }

    private static double Mean(IReadOnlyList<double> xs) => xs.Count == 0 ? 0 : xs.Average();

    private static double MeanD(IEnumerable<SuiteRunResult> runs, string key)
    {
        var vals = runs.Select(r => r.Metrics.TryGetValue(key, out var v) ? ToDouble(v) : double.NaN)
            .Where(x => !double.IsNaN(x)).ToList();
        return vals.Count == 0 ? double.NaN : vals.Average();
    }

    private static double ToDouble(object v) => v switch
    {
        double d => d,
        float f => f,
        int i => i,
        long l => l,
        decimal m => (double)m,
        _ => double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) ? p : double.NaN
    };

    private static string Csv(string s) => s.IndexOfAny([',', '\"', '\n', '\r']) >= 0 ? $"\"{s.Replace("\"", "\"\"")}\"" : s;

    private static string F(double x) => double.IsNaN(x)
        ? ""
        : x.ToString("0.####", CultureInfo.InvariantCulture);
}
