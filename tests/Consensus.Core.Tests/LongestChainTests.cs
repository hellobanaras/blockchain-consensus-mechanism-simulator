using Consensus.Core.Simulation.Chain;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Tests;

public class LongestChainTests
{
    [Fact]
    public void PowBlocksCarryRealProofOfWork()
    {
        var (engine, _) = Runs.Run(Runs.Request(Runs.Pow, rounds: 15));
        var zeros = (int)engine.Context.P("difficultyZeros");
        var mined = engine.Context.Chain.All.Where(b => b.Height > 0).ToList();
        Assert.NotEmpty(mined);
        Assert.All(mined, b =>
        {
            Assert.StartsWith(new string('0', zeros), b.Hash);
            Assert.Equal(b.Hash, ChainState.Sha256Hex($"{b.Header}|{b.Nonce}"));
        });
    }

    [Fact]
    public void PowOrphanRateRisesWithLatencyAcrossThirtySeeds()
    {
        double Orphans(int latency) => Enumerable.Range(1, 30)
            .Sum(seed => Runs.Metric(Runs.Run(Runs.Request(Runs.Pow, rounds: 25, seed: seed, latencyMs: latency)).Engine, "orphans"));

        var fast = Orphans(50);
        var slow = Orphans(500);
        Assert.True(slow > fast, $"orphans at 500 ms = {slow}, at 50 ms = {fast}");
    }

    [Fact]
    public void MajorityAttackerReorganisesTheChainWithinTwentyRounds()
    {
        var (engine, traces) = Runs.Run(Runs.Request(Runs.Pow, rounds: 20, byzantine: 1,
            config: new Dictionary<string, object> { ["attackerHashShare"] = 0.51 }));
        Assert.True(Runs.Metric(engine, "reorgs") >= 1);
        Assert.True(Runs.Metric(engine, "doubleSpends") >= 1);
        Assert.Contains(traces.SelectMany(t => t.Events), e => e.Kind == TraceKind.PrivateRelease);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void HonestMinersNeverDoubleSpend(int seed)
    {
        var (engine, _) = Runs.Run(Runs.Request(Runs.Pow, rounds: 40, seed: seed));
        Assert.Equal(0.0, Runs.Metric(engine, "doubleSpends"));
    }

    [Fact]
    public void DifficultyRetargetsTowardTheTargetInterval()
    {
        var (engine, _) = Runs.Run(Runs.Request(Runs.Pow, rounds: 200, blockMs: 2000));
        var interval = Runs.Metric(engine, "avgBlockTimeMs");
        Assert.InRange(interval, 1500, 2800);
    }

    [Fact]
    public void PoetCheaterIsFlaggedWithinThirtyRounds()
    {
        var (engine, traces) = Runs.Run(Runs.Request(Runs.Poet, rounds: 30, byzantine: 1));
        Assert.True(engine.GetMetrics().ContainsKey("cheaterFlaggedRound"));
        Assert.True(Runs.Metric(engine, "cheaterFlaggedRound") <= 30);
        var flag = traces.SelectMany(t => t.Events).Single(e => e.Kind == TraceKind.Flagged);
        Assert.True(engine.Context.Nodes[flag.Node!.Value].Byzantine);
    }

    [Fact]
    public void PoetFlaggedValidatorProducesNoFurtherBlocks()
    {
        var (engine, _) = Runs.Run(Runs.Request(Runs.Poet, rounds: 60, byzantine: 1));
        var flaggedRound = (long)Runs.Metric(engine, "cheaterFlaggedRound");
        var cheater = engine.Context.Nodes.Single(n => n.Byzantine).Index;
        var canonical = engine.Context.Chain.All.Where(b => b.Canonical && b.Height > 0);
        Assert.DoesNotContain(canonical, b => b.Proposer == cheater && b.Round > flaggedRound);
    }

    [Fact]
    public void PoetHonestWinsAreSpreadEvenly()
    {
        var (engine, _) = Runs.Run(Runs.Request(Runs.Poet, rounds: 700, blockMs: 1000));
        Assert.True(Runs.Metric(engine, "leaderGini") < 0.12);
    }
}
