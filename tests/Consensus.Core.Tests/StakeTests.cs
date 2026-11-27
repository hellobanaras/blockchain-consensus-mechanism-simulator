using Consensus.Core.Models;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Tests;

public class StakeTests
{
    [Fact]
    public void PosEquivocatorIsSlashedInTheSameEpoch()
    {
        var (engine, traces) = Runs.Run(Runs.Request(Runs.Pos, nodes: 8, rounds: 30, byzantine: 1));
        var slotsPerEpoch = (long)engine.Context.P("slotsPerEpoch");
        var equivocation = traces.First(t => t.Events.Any(e => e.Kind == TraceKind.Equivocation));
        var slash = traces.First(t => t.Events.Any(e => e.Kind == TraceKind.Slash));
        Assert.Equal((equivocation.Round - 1) / slotsPerEpoch, (slash.Round - 1) / slotsPerEpoch);
        Assert.True(engine.Context.Nodes.Single(n => n.Byzantine).Slashed);
        Assert.Equal(1.0, Runs.Metric(engine, "equivocations"));
    }

    [Fact]
    public void PosStakeChangesOnlyThroughRewardsAndSlashing()
    {
        var (engine, _) = Runs.Run(Runs.Request(Runs.Pos, nodes: 8, rounds: 40, byzantine: 1));
        var initial = engine.Context.Nodes.Sum(n => n.InitialStake);
        var final = engine.Context.Nodes.Sum(n => n.Stake);
        var issued = Runs.Metric(engine, "issued");
        var slashed = Runs.Metric(engine, "slashedStake");
        Assert.Equal(initial + issued - slashed, final, 1e-2);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void PosFinalityNeedsTwoThirdsOfStakeOnline(int silent, bool finalizes)
    {
        var (engine, _) = Runs.Run(Runs.Request(Runs.Pos, nodes: 8, rounds: 24, byzantine: silent, behavior: "silent", lab: true));
        var online = engine.Context.Nodes.Where(n => !n.Byzantine).Sum(n => n.Stake) / engine.Context.Nodes.Sum(n => n.Stake);
        Assert.Equal(online >= 2.0 / 3, finalizes);
        Assert.Equal(finalizes, Runs.Metric(engine, "finalizedEpoch") >= 0);
    }

    [Fact]
    public void DposCrashedWitnessIsVotedOutWithinTwoElections()
    {
        for (var seed = 1; seed <= 10; seed++)
        {
            var (_, traces) = Runs.Run(Runs.Request(Runs.Dpos, nodes: 12, rounds: 60, seed: seed,
                faults: [new FaultCommand { Type = FaultTypes.Crash, Target = "leader", AtRound = 3 }]));
            var crashed = Convert.ToInt32(((IEnumerable<int>)traces[2].Events.Single(e => e.Kind == TraceKind.FaultApplied).Data!["nodes"]).Single());
            var elections = traces.Skip(3).SelectMany(t => t.Events).Where(e => e.Kind == TraceKind.Election).Take(2).ToList();
            Assert.Contains(elections, e => ((IEnumerable<int>)e.Data!["removed"]).Contains(crashed));
        }
    }

    [Fact]
    public void DposIrreversibleBlockNeedsTwoThirdsOfProducers()
    {
        var (engine, traces) = Runs.Run(Runs.Request(Runs.Dpos, nodes: 12, rounds: 30));
        var k = (int)engine.Context.P("witnessCount");
        var need = 2 * k / 3 + 1;
        var chain = engine.Context.Chain;
        foreach (var e in traces.SelectMany(t => t.Events).Where(e => e.Kind == TraceKind.Finalized))
        {
            var block = chain.All.Single(b => b.Short == e.Block);
            var builders = chain.All.Where(b => b.Canonical && b.Height >= block.Height && b.Round <= traces.First(t => t.Events.Contains(e)).Round)
                .Select(b => b.Proposer).Distinct().Count();
            Assert.True(builders >= need, $"block {block.Short} at height {block.Height} final with {builders} producers, need {need}");
        }
    }
}
