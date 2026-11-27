using System.Diagnostics;
using Consensus.Core.Models;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Tests;

public class PbftTests
{
    [Theory]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(10)]
    [InlineData(13)]
    public void FaultFreeRoundSendsTwoNTimesNMinusOneMessages(int n)
    {
        var (_, traces) = Runs.Run(Runs.Request(Runs.Pbft, nodes: n, rounds: 5));
        Assert.All(traces, t =>
        {
            Assert.True(t.Outcome.Success);
            Assert.Equal(2 * n * (n - 1), t.Outcome.Messages);
        });
    }

    [Fact]
    public void QuorumsFollowTheTwoFPlusOneRule()
    {
        var (_, traces) = Runs.Run(Runs.Request(Runs.Pbft, nodes: 7, rounds: 3));
        var prepared = traces.SelectMany(t => t.Events).Where(e => e.Kind == TraceKind.Prepared).ToList();
        var commits = traces.SelectMany(t => t.Events).Where(e => e.Kind == TraceKind.Commit && e.Data!.ContainsKey("need")).ToList();
        Assert.All(prepared, e => Assert.Equal(4L, Convert.ToInt64(e.Data!["need"])));
        Assert.All(commits, e => Assert.Equal(5L, Convert.ToInt64(e.Data!["need"])));
    }

    [Fact]
    public void EveryCommittedBlockIsFinalImmediately()
    {
        var (engine, _) = Runs.Run(Runs.Request(Runs.Pbft, rounds: 10));
        var canonical = engine.Context.Chain.All.Where(b => b.Canonical && b.Height > 0).ToList();
        Assert.Equal(10, canonical.Count);
        Assert.All(canonical, b => Assert.True(b.Final));
    }

    [Fact]
    public void PrimaryCrashTriggersViewChangeAndStillCommitsInTheSameRound()
    {
        var (engine, traces) = Runs.Run(Runs.Request(Runs.Pbft, rounds: 5,
            faults: [new FaultCommand { Type = FaultTypes.Crash, Target = "leader", AtRound = 2 }]));

        var round = traces[1];
        Assert.Contains(round.Events, e => e.Kind == TraceKind.ViewChange);
        Assert.Contains(round.Events, e => e.Kind == TraceKind.NewView);
        Assert.True(round.Outcome.Success);
        Assert.Equal(1, round.Outcome.Leader);
        Assert.Equal(1.0, Runs.Metric(engine, "successRate"));
        Assert.True(Runs.Metric(engine, "viewChanges") >= 1);
    }

    [Fact]
    public void SilentReplicasBeyondFStopProgressAndLogViewChanges()
    {
        var (engine, traces) = Runs.Run(Runs.Request(Runs.Pbft, nodes: 7, rounds: 3, byzantine: 3, behavior: "silent", lab: true));
        Assert.All(traces, t => Assert.False(t.Outcome.Success));
        Assert.True(Runs.Count(traces, TraceKind.ViewChange) > 0);
        Assert.Equal(0, Runs.Count(traces, TraceKind.Commit));
        Assert.Equal(0.0, Runs.Metric(engine, "successRate"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void EquivocationWithinFNeverCommitsTwoBlocks(int seed)
    {
        var request = Runs.Request(Runs.Pbft, nodes: 7, rounds: 10, byzantine: 2, behavior: "equivocate", seed: seed,
            config: new Dictionary<string, object> { ["byzantineNodes"] = new[] { 0, 3 } });
        var (engine, traces) = Runs.Run(request);
        Assert.Equal(0.0, Runs.Metric(engine, "safetyViolations"));
        Assert.All(traces, t =>
            Assert.True(t.Events.Where(e => e.Kind == TraceKind.Commit).Select(e => e.Block).Distinct().Count() <= 1));
    }

    [Fact]
    public void EquivocationBeyondFViolatesSafetyInLabMode()
    {
        var request = Runs.Request(Runs.Pbft, nodes: 4, rounds: 3, byzantine: 2, behavior: "equivocate", lab: true,
            config: new Dictionary<string, object> { ["byzantineNodes"] = new[] { 0, 1 } });
        var (engine, traces) = Runs.Run(request);
        Assert.True(Runs.Metric(engine, "safetyViolations") >= 1);
        var violation = traces.SelectMany(t => t.Events).First(e => e.Kind == TraceKind.SafetyViolation);
        Assert.NotEqual(violation.Data!["a"], violation.Data["b"]);
    }

    [Fact]
    public void ViewTimeoutIsAPolicy()
    {
        var engine = Runs.Engine(Runs.Request(Runs.Pbft));
        Assert.Contains(engine.DescribePolicies(), p => p.Key == "viewTimeoutMs");
        Assert.True(engine.EnqueuePolicy("viewTimeoutMs", 1200));
        var trace = engine.PlanNextRound();
        var change = Assert.Single(trace.Events, e => e.Kind == TraceKind.PolicyChanged);
        Assert.Equal("viewTimeoutMs", change.Data!["key"]);
        Assert.Equal(1200.0, engine.Context.P("viewTimeoutMs"));
        Assert.False(engine.EnqueuePolicy("noSuchPolicy", 1));
    }

    [Fact]
    public void BatchRunOfTenReplicasForOneHundredRoundsIsFast()
    {
        Runs.Run(Runs.Request(Runs.Pbft, nodes: 10, rounds: 5));
        var watch = Stopwatch.StartNew();
        var (_, traces) = Runs.Run(Runs.Request(Runs.Pbft, nodes: 10, rounds: 100));
        watch.Stop();
        Assert.Equal(100, traces.Count);
        Assert.True(watch.ElapsedMilliseconds < 2000, $"100 rounds took {watch.ElapsedMilliseconds} ms");
    }
}
