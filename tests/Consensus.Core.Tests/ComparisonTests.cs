using System.Collections.Concurrent;
using Consensus.Core.Enums;
using Consensus.Core.Simulation.Teaching;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Tests;

/// <summary>Every "what to notice" bullet on the Compare page is a claim these tests hold the engine to.</summary>
public class ComparisonTests
{
    private const ConsensusAlgorithm Pbft = ConsensusAlgorithm.PracticalByzantineFaultTolerance;
    private const ConsensusAlgorithm Pow = ConsensusAlgorithm.ProofOfWork;
    private const ConsensusAlgorithm Pos = ConsensusAlgorithm.ProofOfStake;
    private const ConsensusAlgorithm Dpos = ConsensusAlgorithm.DelegatedProofOfStake;
    private const ConsensusAlgorithm Poet = ConsensusAlgorithm.ProofOfElapsedTime;

    private static readonly ConsensusAlgorithm[] All = [Pbft, Pow, Pos, Dpos, Poet];
    private static readonly ConcurrentDictionary<(string, ConsensusAlgorithm), ComparisonRun> Runs = new();

    [Fact]
    public void KeyRoundTrips()
    {
        Assert.Equal("PBFT-PoW-PoS.n7.l50.b1000.s7.d20.healthy", ComparisonSetup.Default.Key);
        var wide = new ComparisonSetup([Poet, Dpos, Pos, Pow, Pbft], 13, 250, 2000, 424242, 30, "partition");
        foreach (var setup in new[] { ComparisonSetup.Default, wide })
        {
            Assert.True(ComparisonSetup.TryParse(setup.Key, out var parsed));
            Assert.Equal(setup.Protocols, parsed.Protocols);
            Assert.Equal(setup with { Protocols = parsed.Protocols }, parsed);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("PBFT.n7.l50.b1000.s7.d20.healthy")]
    [InlineData("PBFT-PBFT.n7.l50.b1000.s7.d20.healthy")]
    [InlineData("PBFT-Raft.n7.l50.b1000.s7.d20.healthy")]
    [InlineData("PBFT-PoW.n3.l50.b1000.s7.d20.healthy")]
    [InlineData("PBFT-PoW.n+7.l50.b1000.s7.d20.healthy")]
    [InlineData("PBFT-PoW.x7.l50.b1000.s7.d20.healthy")]
    [InlineData("PBFT-PoW.n7.l50.b1000.s-1.d20.healthy")]
    [InlineData("PBFT-PoW.n7.l50.b1000.s7.d500.healthy")]
    [InlineData("PBFT-PoW.n7.l50.b1000.s7.d20.meteor")]
    [InlineData("PBFT-PoW.n7.l50.b1000.s7.d20")]
    [InlineData("PBFT-PoW.n7.l50.b1000.s7.d20.healthy.extra")]
    public void RejectsMalformedKeys(string? key) => Assert.False(ComparisonSetup.TryParse(key, out _));

    [Fact]
    public void EveryProtocolPlaysTheSameWorld()
    {
        foreach (var scenario in ComparisonSetup.Scenarios)
        {
            var setup = Setup(scenario.Id) with { Protocols = All };
            var requests = setup.Protocols.Select(setup.Request).ToList();
            Assert.All(requests, r => Assert.Empty(r.Validate()));
            Assert.Single(requests
                .Select(r => (r.NodeCount, r.NetworkTopology, r.NetworkLatencyMs, r.BlockTimeMs, r.TransactionsPerBlock, r.RandomSeed))
                .Distinct());
            Assert.Single(requests.Select(r => TraceJson.Serialize(r.Faults)).Distinct());
            Assert.Equal(scenario.Id == "healthy", requests[0].Faults.Count == 0);
        }
    }

    [Theory]
    [InlineData(Pbft)]
    [InlineData(Pow)]
    [InlineData(Poet)]
    public void PlayIsDeterministicAndCoversTheSameTime(ConsensusAlgorithm algorithm)
    {
        var setup = Setup("crash-f1");
        var a = ComparisonSetup.Play(setup, algorithm);
        var b = ComparisonSetup.Play(setup, algorithm);

        Assert.Equal(TraceJson.Serialize(a.Rounds), TraceJson.Serialize(b.Rounds));
        Assert.Equal(a.Points, b.Points);
        Assert.Equal(a.Rounds.Count, a.Points.Count);
        Assert.True(a.Rounds[^1].EndT >= setup.Seconds * 1000.0);
        Assert.True(a.Rounds[^2].EndT < setup.Seconds * 1000.0);
        Assert.All(a.Points.Zip(a.Points.Skip(1)), pair => Assert.True(pair.Second.T > pair.First.T));
    }

    [Fact]
    public void HealthyPbftFinalizesFastestAtTheHighestMessageCost()
    {
        var pbft = End("healthy", Pbft);
        foreach (var other in All.Skip(1))
        {
            var end = End("healthy", other);
            Assert.True(pbft.FinalityLagMs < end.FinalityLagMs, $"{other}: lag {end.FinalityLagMs} vs PBFT {pbft.FinalityLagMs}");
            Assert.True(pbft.MessagesPerBlock > end.MessagesPerBlock, $"{other}: {end.MessagesPerBlock} messages per block");
            Assert.True(pbft.LeaderGini >= end.LeaderGini, $"{other}: leader Gini {end.LeaderGini} vs PBFT {pbft.LeaderGini}");
        }
    }

    [Fact]
    public void CrashingFNodesLeavesEveryProtocolLive()
    {
        var (from, to) = Window();
        var pbft = Run("crash-f", Pbft);
        Assert.True(Final(pbft, to) - Final(pbft, from) >= 4);
        Assert.True(pbft.PointAt(to)!.MessagesPerBlock < End("healthy", Pbft).MessagesPerBlock);

        foreach (var other in new[] { Pow, Pos })
        {
            var run = Run("crash-f", other);
            Assert.True(run.PointAt(to)!.Blocks > run.PointAt(from)!.Blocks, $"{other} made no blocks during the crash");
            Assert.True(End("crash-f", other).FinalHeight > Final(run, to), $"{other} finalized nothing after the crash");
        }
    }

    [Fact]
    public void CrashingFPlusOneHaltsPbftUntilTheNodesRecover()
    {
        var (from, to) = Window();
        var pbft = Run("crash-f1", Pbft);
        Assert.Equal(Final(pbft, from), Final(pbft, to));
        var resumed = pbft.Points.First(p => p.FinalHeight > Final(pbft, to)).T;
        Assert.InRange(resumed - to, 0, 5000);
        Assert.Equal(0, pbft.PointAt(to)!.ViewChanges);
        Assert.NotEqual(Primary(pbft, from), Primary(pbft, resumed));

        var pow = Run("crash-f1", Pow);
        Assert.True(pow.PointAt(to)!.Blocks > pow.PointAt(from)!.Blocks);

        var pos = Run("crash-f1", Pos);
        Assert.Equal(Final(pos, from), Final(pos, to));
        Assert.True(pos.PointAt(to)!.Blocks > pos.PointAt(from)!.Blocks);
        var healthy = Run("healthy", Pos);
        Assert.True(Final(healthy, to) > Final(healthy, from), "healthy PoS should finalize in the same window");
    }

    [Fact]
    public void PartitionForksTheChainsHaltsPbftAndKeepsSafety()
    {
        var (from, to) = Window();
        var pbft = Run("partition", Pbft);
        Assert.Equal(Final(pbft, from), Final(pbft, to));

        var pow = Run("partition", Pow);
        Assert.True(pow.PointAt(to)!.Blocks > pow.PointAt(from)!.Blocks);
        Assert.True(End("partition", Pow).Orphans > End("healthy", Pow).Orphans);

        var pos = Run("partition", Pos);
        Assert.Equal(Final(pos, from), Final(pos, to));
        Assert.True(End("partition", Pos).Orphans > End("healthy", Pos).Orphans);

        Assert.All(All, algorithm => Assert.Equal(0, End("partition", algorithm).SafetyViolations));
    }

    [Fact]
    public void SlowLinksTripPbftsViewTimerButNotTheSlotClocks()
    {
        var (from, to) = Window();
        var pbft = Run("slow", Pbft);
        var before = pbft.PointAt(from)!;
        var during = pbft.PointAt(to)!;
        Assert.True(during.ViewChanges > before.ViewChanges);
        Assert.True(during.MessagesPerBlock > before.MessagesPerBlock);
        var worst = pbft.Points.Where(p => p.T > from && p.T <= to).Max(p => p.LastFinalityLagMs);
        Assert.True(worst > 3 * before.LastFinalityLagMs, $"newest-block lag peaked at {worst} ms");
        Assert.True(End("slow", Pbft).LastFinalityLagMs < 2 * before.LastFinalityLagMs);

        foreach (var slotted in new[] { Pos, Dpos })
            Assert.Equal(End("healthy", slotted).Blocks, End("slow", slotted).Blocks);
    }

    private static ComparisonSetup Setup(string scenario) => ComparisonSetup.Default with { Scenario = scenario };

    private static ComparisonRun Run(string scenario, ConsensusAlgorithm algorithm) =>
        Runs.GetOrAdd((scenario, algorithm), key => ComparisonSetup.Play(Setup(key.Item1), key.Item2));

    private static ComparisonPoint End(string scenario, ConsensusAlgorithm algorithm) => Run(scenario, algorithm).Points[^1];

    private static int Final(ComparisonRun run, double t) => run.PointAt(t)?.FinalHeight ?? 0;

    private static int? Primary(ComparisonRun run, double t) =>
        run.Rounds.SelectMany(r => r.Events).LastOrDefault(e => e.Kind == TraceKind.LeaderElected && e.T <= t)?.Node;

    private static (double From, double To) Window()
    {
        var setup = ComparisonSetup.Default;
        return (setup.FaultAtSeconds * 1000, (setup.FaultAtSeconds + setup.FaultSeconds) * 1000);
    }
}
