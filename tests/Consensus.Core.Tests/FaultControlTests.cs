using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Tests;

public class FaultControlTests
{
    [Fact]
    public void ClearAllRestoresConnectivityAndHonestBehaviour()
    {
        var engine = Runs.Engine(Runs.Request(Runs.Pbft, rounds: 8));
        engine.EnqueueFault(new FaultCommand { Type = FaultTypes.Crash, Nodes = [3] });
        engine.EnqueueFault(new FaultCommand { Type = FaultTypes.Byzantine, Nodes = [2], Behavior = "silent" });
        engine.EnqueueFault(new FaultCommand { Type = FaultTypes.Partition, Nodes = [0, 1] });
        engine.EnqueueFault(new FaultCommand { Type = FaultTypes.Latency, LatencyScale = 3 });
        engine.PlanNextRound();
        engine.EnqueueFault(new FaultCommand { Type = FaultTypes.ClearAll });
        var recovered = engine.PlanNextRound();

        Assert.All(engine.Context.Nodes, n =>
        {
            Assert.False(n.Down);
            Assert.False(n.Byzantine);
            Assert.Equal("honest", n.Behavior);
        });
        Assert.Null(engine.Context.Network.Partition);
        Assert.Equal(1, engine.Context.Network.LatencyScale);
        Assert.True(recovered.Outcome.Success);
        Assert.Contains(recovered.Events, e => e.Kind == TraceKind.FaultCleared && (string)e.Data!["type"] == FaultTypes.ClearAll);
    }

    [Fact]
    public void RepeatedCrashReplacesItsTimerWithoutExtendingOtherNodes()
    {
        var engine = Runs.Engine(Runs.Request(Runs.Pbft, nodes: 7, rounds: 12));
        engine.EnqueueFault(new FaultCommand { Type = FaultTypes.Crash, Nodes = [5, 6], DurationSeconds = 3 });
        engine.PlanNextRound();
        engine.EnqueueFault(new FaultCommand { Type = FaultTypes.Crash, Nodes = [5] });
        while (engine.Now < 6000) engine.PlanNextRound();

        Assert.True(engine.Context.Nodes[5].Down);
        Assert.False(engine.Context.Nodes[6].Down);
    }

    [Fact]
    public void NewPartitionIsNotHealedByAnOlderTimer()
    {
        var engine = Runs.Engine(Runs.Request(Runs.Pow, rounds: 20));
        engine.EnqueueFault(new FaultCommand { Type = FaultTypes.Partition, Nodes = [0, 1], DurationSeconds = 3 });
        engine.PlanNextRound();
        engine.EnqueueFault(new FaultCommand { Type = FaultTypes.Partition, Nodes = [0] });
        while (engine.Now < 6000) engine.PlanNextRound();

        Assert.NotNull(engine.Context.Network.Partition);
        Assert.Equal([0], engine.Context.Network.Partition![0]);
    }

    [Fact]
    public void SeekingToALaterRoundPreservesChangedByzantineBehaviour()
    {
        var engine = Runs.Engine(Runs.Request(Runs.Pbft, rounds: 4));
        engine.EnqueueFault(new FaultCommand { Type = FaultTypes.Byzantine, Nodes = [2], Behavior = "silent" });
        engine.PlanNextRound();
        var later = engine.PlanNextRound();

        Assert.Contains(2, later.Snapshot.Byzantine);
        var behaviors = Assert.IsType<string[]>(later.Snapshot.Proto["behaviors"]);
        Assert.Equal("silent", behaviors[2]);
        Assert.Equal("honest", engine.Header.Nodes[2].Behavior);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void InvalidPolicyNumbersCannotPoisonTheEngine(double invalid)
    {
        var engine = Runs.Engine(Runs.Request(Runs.Pbft));
        var original = engine.Context.P("viewTimeoutMs");
        Assert.False(engine.EnqueuePolicy("viewTimeoutMs", invalid));
        Assert.False(engine.Context.Policies.TrySet("viewTimeoutMs", invalid, out _));
        Assert.Equal(original, engine.Context.P("viewTimeoutMs"));
        Assert.True(engine.PlanNextRound().Outcome.Success);
    }
}
