using System.Text.Json;
using Consensus.Core.Analytics;
using Consensus.Core.Simulation.Teaching;

namespace Consensus.Core.Tests;

public class ExperimentSuiteTests
{
    [Fact]
    public void S7ReportsConsensusCadenceProxyWithoutClaimingMeasuredFlCoordination()
    {
        var results = ExperimentSuiteRunner.ExecuteFile(Suite("S7-federated-learning.json"), 1);
        Assert.Equal(3, results.Count);
        Assert.All(results, r =>
        {
            Assert.True(Convert.ToDouble(r.Metrics["consensusRoundCadenceMs"]) > 0);
            Assert.Equal(10, Convert.ToInt32(r.Metrics["declaredFlParticipants"]));
            Assert.False(r.Metrics.ContainsKey("flRoundMs"));
            Assert.False(r.Metrics.ContainsKey("flCoordinationMs"));
        });
    }

    [Fact]
    public void PbftBoundaryDistinguishesFAndFPlusOneSilentReplicas()
    {
        var results = ExperimentSuiteRunner.ExecuteFile(Suite("S4-byzantine-matrix.json"), 1);
        var within = Assert.Single(results, r => r.RunId == "S4-PBFT-f3");
        var beyond = Assert.Single(results, r => r.RunId == "S4-PBFT-f4");
        Assert.Equal(1, Convert.ToDouble(within.Metrics["successRate"]));
        Assert.Equal(0, Convert.ToDouble(beyond.Metrics["successRate"]));
        Assert.Equal(0, Convert.ToInt32(beyond.Metrics["blocks"]));
        Assert.False(beyond.Metrics.ContainsKey("finalityLagP95"));
        Assert.False(beyond.Metrics.ContainsKey("messagesPerBlock"));
    }

    [Fact]
    public void EvidenceContainsRawIndependentSeedsReproducibleHashesAndDeclaredWarmupPolicy()
    {
        var dir = Path.Combine(Path.GetTempPath(), "consensus-evidence-" + Guid.NewGuid());
        try
        {
            ExperimentSuiteRunner.WriteSummary(Suite("S1-baseline.json"), dir, 2);
            using var runs = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "runs.json")));
            Assert.Equal(10, runs.RootElement.GetArrayLength());
            var first = runs.RootElement[0];
            var second = runs.RootElement[1];
            Assert.Equal(first.GetProperty("seed").GetInt32() + 1, second.GetProperty("seed").GetInt32());
            Assert.Equal(second.GetProperty("seed").GetInt32(), second.GetProperty("configuration").GetProperty("request").GetProperty("AlgorithmConfiguration").GetProperty("seed").GetInt32());
            var hash = first.GetProperty("traceSha256").GetString();
            Assert.Equal(64, hash!.Length);
            var rerun = ExperimentSuiteRunner.ExecuteFile(Suite("S1-baseline.json"), 1);
            Assert.Equal(hash, rerun[0].TraceSha256);
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "manifest.json")));
            Assert.Equal(0, manifest.RootElement.GetProperty("warmup").GetProperty("excludedRounds").GetInt32());
            Assert.Equal(64, manifest.RootElement.GetProperty("suiteSha256").GetString()!.Length);
            Assert.NotEmpty(File.ReadAllText(Path.Combine(dir, "statistics.csv")));
            var summary = ProtocolSuitability.ParseSummaryCsv(File.ReadAllText(Path.Combine(dir, "summary.csv")));
            Assert.All(summary, row => Assert.Equal("", row["consensusRoundCadenceMsMean"]));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void ZeroRepetitionsAreRejected() => Assert.Throws<ArgumentOutOfRangeException>(() =>
        ExperimentSuiteRunner.ExecuteFile(Suite("S1-baseline.json"), 0));

    [Fact]
    public void PartitionSuiteRecordsSeparationHealingAndObservedRecovery()
    {
        var runs = ExperimentSuiteRunner.ExecuteFile(Suite("S5-partition-fault.json"), 1);
        Assert.Equal(5, runs.Count);
        Assert.All(runs, r =>
        {
            var onset = Convert.ToDouble(r.Metrics["partitionStartMs"]);
            Assert.True(onset >= 120000);
            Assert.True(Convert.ToDouble(r.Metrics["partitionHealMs"]) >= onset + 60000);
            Assert.True(Convert.ToDouble(r.Metrics["healToFirstSuccessfulRoundEndMs"]) > 0);
        });
        Assert.Equal(0, runs.Single(r => r.RunId == "S5-PBFT").Metrics["partitionSuccessfulRounds"]);
    }

    [Fact]
    public void SuiteRejectsUnrecognizedProtocolPolicy()
    {
        var text = File.ReadAllText(Suite("S1-baseline.json")).Replace("\"seed\": 42", "\"unusedExperimentKnob\": 4");
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, text);
            Assert.Throws<InvalidDataException>(() => ExperimentSuiteRunner.ExecuteFile(file, 1));
        }
        finally { File.Delete(file); }
    }

    static string Suite(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "BlockchainConsensusSimulator.sln"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("repo root not found"), "docs", "experiments", name);
    }
}
