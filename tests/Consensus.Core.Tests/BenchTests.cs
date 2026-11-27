using System.Collections.Concurrent;
using Consensus.Core.Enums;
using Consensus.Core.Simulation.Teaching;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Tests;

/// <summary>Every Playground preset's "look for" line is a claim these tests hold the engine to.</summary>
public class BenchTests
{
    private static readonly ConcurrentDictionary<string, BenchRun> Played = new();

    [Fact]
    public void KeyRoundTrips()
    {
        Assert.Equal("PBFT~n7~FullMesh~l50~b1000~s7~r40~y0~healthy", BenchSetup.Default(Runs.Pbft).Key);
        var busy = (BenchSetup.Default(Runs.Pow) with
        {
            Nodes = 25, Topology = NetworkTopologyType.SmallWorld, LatencyMs = 500, BlockMs = 10_000, Seed = 999_999, Rounds = 100,
            Byzantine = 12, Behavior = "privateChain", AttackerPercent = 45, Fault = "partition", LabMode = true
        }).WithPolicy("difficultyZeros", 4).WithPolicy("confirmations", 6);
        Assert.Equal("PoW~n25~SmallWorld~l500~b10000~s999999~r100~y12-privateChain-45~partition~lab~confirmations=6,difficultyZeros=4", busy.Key);

        foreach (var setup in BenchSetup.Presets.Select(p => p.Setup).Append(busy))
        {
            Assert.True(BenchSetup.TryParse(setup.Key, out var parsed), setup.Key);
            Assert.Equal(setup.Key, parsed.Key);
        }
        Assert.True(BenchSetup.TryParse("PoS~n7~FullMesh~l50~b1000~s7~r40~y1~healthy", out var defaulted));
        Assert.Equal("equivocate", defaulted.Behavior);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r40~y0")]
    [InlineData("Raft~n7~FullMesh~l50~b1000~s7~r40~y0~healthy")]
    [InlineData("PBFT~n3~FullMesh~l50~b1000~s7~r40~y0~healthy")]
    [InlineData("PoW~n26~FullMesh~l50~b1000~s7~r40~y0~healthy")]
    [InlineData("PBFT~n7~Mesh~l50~b1000~s7~r40~y0~healthy")]
    [InlineData("PBFT~n7~1~l50~b1000~s7~r40~y0~healthy")]
    [InlineData("PBFT~n7~FullMesh~l1~b1000~s7~r40~y0~healthy")]
    [InlineData("PBFT~n7~FullMesh~l50~b100~s7~r40~y0~healthy")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r500~y0~healthy")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r40~y7-silent~healthy")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r40~y1-privateChain~healthy")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r40~y1-silent-30~healthy")]
    [InlineData("PoW~n7~FullMesh~l50~b1000~s7~r40~y1-privateChain-95~healthy")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r40~y0-silent~healthy")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r40~y0~meteor")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r40~y0~healthy~viewTimeoutMs")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r40~y0~healthy~viewTimeoutMs=NaN")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r40~y0~healthy~view-timeout=5")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r40~y0~healthy~a=1,a=2")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r40~y0~healthy~a=1~b=2")]
    [InlineData("PBFT~n7~FullMesh~l50~b1000~s7~r40~y0~healthy~lab~lab")]
    public void RejectsMalformedKeys(string? key) => Assert.False(BenchSetup.TryParse(key, out _));

    [Fact]
    public void NormalizeKeepsOnlyOverridesThatChangeTheRun()
    {
        var setup = BenchSetup.Default(Runs.Pbft)
            .WithPolicy("viewTimeoutMs", 99_999)
            .WithPolicy("maxViewChanges", 4)
            .WithPolicy("batchIntervalMs", 500)
            .WithPolicy("difficultyZeros", 2) with { Byzantine = 2 };
        var normal = setup.Normalize();
        Assert.Equal("PBFT~n7~FullMesh~l50~b1000~s7~r40~y2-silent~healthy~viewTimeoutMs=20000", normal.Key);
        Assert.Equal(normal.Key, normal.Normalize().Key);
        Assert.Null((BenchSetup.Default(Runs.Pos) with { Byzantine = 1, AttackerPercent = 40 }).Normalize().AttackerPercent);
        Assert.Null((BenchSetup.Default(Runs.Pbft) with { Behavior = "silent" }).Normalize().Behavior);
        Assert.All(Runs.All, protocol =>
            Assert.Single(BenchSetup.Default(protocol).Defaults(), d => BenchSetup.IntervalPolicies.Contains(d.Key) && d.Value == 1000));
    }

    [Fact]
    public void OverridesAndTheAdversaryReachTheEngine()
    {
        var run = Play(Preset("pbft-impatient").Setup);
        Assert.Equal(100, run.Header.Policies.Single(p => p.Key == "viewTimeoutMs").Value);
        var config = Preset("pow-majority").Setup.Request().AlgorithmConfiguration;
        Assert.Equal("privateChain", config["byzantineBehavior"]);
        Assert.Equal(0.55, config["attackerHashShare"]);
    }

    [Fact]
    public void EveryPresetIsAValidNormalizedExperiment()
    {
        Assert.Equal(BenchSetup.Presets.Count, BenchSetup.Presets.Select(p => p.Id).Distinct().Count());
        Assert.All(Runs.All, protocol => Assert.Contains(BenchSetup.Presets, p => p.Setup.Protocol == protocol));
        foreach (var preset in BenchSetup.Presets)
        {
            Assert.Empty(preset.Setup.Validate());
            Assert.Equal(preset.Setup.Key, preset.Setup.Normalize().Key);
            var reference = preset.Reference ?? preset.Setup.Baseline;
            Assert.Empty(reference.Validate());
            Assert.Equal(reference.Key, reference.Normalize().Key);
            Assert.NotEqual(preset.Setup.Key, reference.Key);
        }
    }

    [Fact]
    public void PlayIsDeterministic()
    {
        var setup = Preset("pow-fast-blocks").Setup;
        Assert.Equal(TraceJson.Serialize(setup.Play().Metrics), TraceJson.Serialize(setup.Play().Metrics));
    }

    [Fact]
    public void LyingReplicasWithinFCostMessagesButNotSafety()
    {
        var (run, reference) = Measure("pbft-equivocate");
        Assert.True(run.Header.Nodes[0].Byz);
        Assert.True(M(run, "equivocations") >= 1);
        Assert.Equal(0, M(run, "safetyViolations"));
        Assert.True(M(run, "messagesPerBlock") > M(reference, "messagesPerBlock"));
    }

    [Fact]
    public void OneLiarTooManyBreaksSafety()
    {
        var (run, reference) = Measure("pbft-beyond-f");
        Assert.True(M(run, "safetyViolations") >= 1);
        Assert.Equal(0, M(reference, "safetyViolations"));
    }

    [Fact]
    public void AnImpatientTimerReplacesHealthyPrimaries()
    {
        var (run, reference) = Measure("pbft-impatient");
        Assert.Equal(0, M(reference, "viewChanges"));
        Assert.True(M(run, "viewChanges") >= 1);
        Assert.True(M(run, "messagesPerBlock") > M(reference, "messagesPerBlock"));
        Assert.Equal(0, M(run, "safetyViolations"));
    }

    [Fact]
    public void BlocksFasterThanTheNetworkOrphanMore()
    {
        var (run, reference) = Measure("pow-fast-blocks");
        Assert.True(M(run, "orphanRate") > 2 * M(reference, "orphanRate"));
        Assert.True(M(run, "reorgs") > M(reference, "reorgs"));
    }

    [Fact]
    public void AMajorityAttackerRevertsSettledBlocks() =>
        Assert.True(M(Measure("pow-majority").Run, "settledReverted") >= 1);

    [Fact]
    public void AMinorityAttackerUsuallyFailsButCanGetLucky()
    {
        Assert.Equal(0, M(Measure("pow-minority").Run, "settledReverted"));
        Assert.True(M(Measure("pow-minority", seed: 2).Run, "settledReverted") >= 1);
    }

    [Fact]
    public void ADoubleSigningValidatorIsSlashed()
    {
        var run = Measure("pos-double-sign").Run;
        Assert.True(M(run, "equivocations") >= 1);
        Assert.True(M(run, "slashes") >= 1);
    }

    [Fact]
    public void FinalityWaitsWhileAThirdOfTheStakeIsOffline()
    {
        var preset = Preset("pos-offline-third");
        var (run, reference) = Measure(preset.Id);
        var fault = Assert.Single(preset.Setup.Request().Faults);
        var from = fault.TriggerAtSeconds!.Value * 1000;
        var to = from + fault.DurationSeconds!.Value * 1000;
        int During(BenchRun r, TraceKind kind) =>
            r.Rounds.SelectMany(x => x.Events).Count(e => e.Kind == kind && e.T >= from && e.T <= to);

        Assert.Equal(3, fault.Nodes!.Length);
        Assert.True(fault.Nodes.Sum(i => run.Header.Nodes[i].Stake) > run.Header.Nodes.Sum(n => n.Stake) / 3);
        Assert.True(During(run, TraceKind.BlockFound) >= 3);
        Assert.Equal(0, During(run, TraceKind.Finalized));
        Assert.True(During(reference, TraceKind.Finalized) >= 1);
    }

    [Fact]
    public void ShorterEpochsFinalizeSooner()
    {
        var (run, reference) = Measure("pos-short-epochs");
        Assert.True(M(run, "finalityLagP50") < 0.7 * M(reference, "finalityLagP50"));
    }

    [Theory]
    [InlineData("dpos-skip", "slotsMissed")]
    [InlineData("dpos-double-sign", "equivocations")]
    public void VotersRemoveAMisbehavingProducer(string id, string misbehaviour)
    {
        var run = Measure(id).Run;
        Assert.True(M(run, misbehaviour) >= 1);
        Assert.NotNull(run.Metric("faultyWitnessRemovedRound"));
    }

    [Fact]
    public void FewerProducersConcentrateBlocksAndFinalizeSooner()
    {
        var (run, reference) = Measure("dpos-few-producers");
        Assert.Equal(3, run.Rounds.Where(r => r.Outcome.Success).Select(r => r.Outcome.Leader).Distinct().Count());
        Assert.True(M(run, "leaderGini") > M(reference, "leaderGini") + 0.15);
        Assert.True(M(run, "finalityLagP50") < M(reference, "finalityLagP50"));
    }

    [Fact]
    public void TheZTestFlagsACompromisedEnclave() =>
        Assert.NotNull(Measure("poet-compromised").Run.Metric("cheaterFlaggedRound"));

    [Fact]
    public void ASubtleCheaterWinsMoreWithoutBeingFlagged()
    {
        var run = Measure("poet-subtle").Run;
        Assert.Null(run.Metric("cheaterFlaggedRound"));
        var cheater = run.Header.Nodes.Single(n => n.Byz).I;
        var wins = run.Rounds.Where(r => r.Outcome.Success).ToList();
        Assert.True(wins.Count(r => r.Outcome.Leader == cheater) > 1.5 * wins.Count / run.Header.Nodes.Count);
    }

    private static BenchPreset Preset(string id) => BenchSetup.Presets.Single(p => p.Id == id);

    private static BenchRun Play(BenchSetup setup) => Played.GetOrAdd(setup.Key, _ => setup.Play());

    private static (BenchRun Run, BenchRun Reference) Measure(string id, int? seed = null)
    {
        var preset = Preset(id);
        var setup = seed is { } s ? preset.Setup with { Seed = s } : preset.Setup;
        var reference = (preset.Reference ?? preset.Setup.Baseline) with { Seed = setup.Seed };
        return (Play(setup), Play(reference));
    }

    private static double M(BenchRun run, string key) => run.Metric(key) ?? 0;
}
