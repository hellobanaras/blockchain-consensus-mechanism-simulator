using Consensus.Core.Analytics;
using Consensus.Core.Enums;
using Consensus.Core.Models;
using Consensus.Core.Simulation.Engine;

namespace Consensus.Core.Tests;

public class PacerTests
{
    [Theory]
    [InlineData(ConsensusAlgorithm.PracticalByzantineFaultTolerance)]
    [InlineData(ConsensusAlgorithm.ProofOfWork)]
    [InlineData(ConsensusAlgorithm.ProofOfStake)]
    public void SegmentsCoverTheRoundAndFitTheWallClockBudget(ConsensusAlgorithm algorithm)
    {
        var (engine, traces) = Runs.Run(Runs.Request(algorithm, rounds: 8));
        foreach (var trace in traces)
        {
            var pace = Pacer.Compute(trace, engine.Header.LatencyMs, autoPace: true);
            Assert.Equal(trace.StartT, pace[0][0]);
            Assert.Equal(trace.EndT, pace[^1][1], 3);
            for (var i = 1; i < pace.Count; i++) Assert.Equal(pace[i - 1][1], pace[i][0], 6);
            Assert.All(pace, s => Assert.True(s[2] > 0));

            var wall = Pacer.WallMs(pace, trace.StartT, trace.EndT, 1);
            Assert.InRange(wall, Pacer.MinRoundWallMs - 1, Pacer.MaxRoundWallMs + 1);
            Assert.Equal(trace.EndT, Pacer.Advance(pace, trace.StartT, wall, 1), 1);
            Assert.Equal(trace.EndT, Pacer.Advance(pace, trace.StartT, wall / 4, 4), 1);
        }
    }

    [Fact]
    public void WithoutAutoPaceVirtualTimeRunsAtWallClockSpeed()
    {
        var (_, traces) = Runs.Run(Runs.Request(Runs.Pbft, rounds: 1));
        var pace = Pacer.Compute(traces[0], 50, autoPace: false);
        Assert.Single(pace);
        Assert.Equal(traces[0].EndT - traces[0].StartT, Pacer.WallMs(pace, traces[0].StartT, traces[0].EndT, 1), 3);
    }

    [Fact]
    public void MessageFlightsPlaySlowerThanIdleGaps()
    {
        var (_, traces) = Runs.Run(Runs.Request(Runs.Pbft, rounds: 1));
        var trace = traces[0];
        var pace = Pacer.Compute(trace, 50, autoPace: true);
        var flight = trace.Events.First(e => e.Kind == Consensus.Core.Simulation.Trace.TraceKind.MsgSend).T + 1;
        Assert.True(Pacer.RateAt(pace, flight) < Pacer.RateAt(pace, trace.EndT - 1));
    }
}

public class FairnessMetricsTests
{
    [Fact]
    public void GiniKnownAnswers()
    {
        Assert.Equal(0, FairnessMetrics.ComputeGini([5, 5, 5, 5]), 9);
        Assert.Equal(0.75, FairnessMetrics.ComputeGini([0, 0, 0, 10]), 9);
        Assert.Equal(0.25, FairnessMetrics.ComputeGini([1, 3]), 9);
        Assert.Equal(0, FairnessMetrics.ComputeGini([]), 9);
    }

    [Fact]
    public void ShannonEntropyKnownAnswers()
    {
        Assert.Equal(2, FairnessMetrics.ComputeShannonEntropy([1, 1, 1, 1]), 9);
        Assert.Equal(0, FairnessMetrics.ComputeShannonEntropy([7, 0, 0]), 9);
        Assert.Equal(1, FairnessMetrics.ComputeShannonEntropy([3, 3]), 9);
    }

    [Fact]
    public void PercentileMatchesNumPyLinearInterpolation()
    {
        Assert.Equal(2.5, FairnessMetrics.Percentile([1, 2, 3, 4], 50), 9);
        Assert.Equal(3.85, FairnessMetrics.Percentile([1, 2, 3, 4], 95), 9);
        Assert.Equal(1, FairnessMetrics.Percentile([1, 2, 3, 4], 0), 9);
        Assert.Equal(7, FairnessMetrics.Percentile([7], 99), 9);
    }

    [Fact]
    public void NakamotoCoefficientKnownAnswers()
    {
        Assert.Equal(2, FairnessMetrics.NakamotoCoefficient([40, 30, 20, 10], 0.5));
        Assert.Equal(1, FairnessMetrics.NakamotoCoefficient([40, 30, 20, 10], 1.0 / 3));
        Assert.Equal(3, FairnessMetrics.NakamotoCoefficient([25, 25, 25, 25], 0.5));
        Assert.Equal(0, FairnessMetrics.NakamotoCoefficient([], 0.5));
    }
}

public class ValidationTests
{
    [Theory]
    [InlineData(ConsensusAlgorithm.PracticalByzantineFaultTolerance, 7, 2, false, true)]
    [InlineData(ConsensusAlgorithm.PracticalByzantineFaultTolerance, 7, 3, false, false)]
    [InlineData(ConsensusAlgorithm.PracticalByzantineFaultTolerance, 7, 3, true, true)]
    [InlineData(ConsensusAlgorithm.PracticalByzantineFaultTolerance, 3, 0, false, false)]
    [InlineData(ConsensusAlgorithm.ProofOfStake, 8, 3, false, true)]
    [InlineData(ConsensusAlgorithm.ProofOfStake, 8, 4, false, false)]
    [InlineData(ConsensusAlgorithm.ProofOfWork, 2, 0, false, false)]
    [InlineData(ConsensusAlgorithm.ProofOfWork, 101, 0, false, false)]
    public void ByzantineBoundAndSizeAreEnforced(ConsensusAlgorithm algorithm, int nodes, int byzantine, bool lab, bool valid)
    {
        var request = Runs.Request(algorithm, nodes: nodes, byzantine: byzantine, lab: lab);
        Assert.Equal(valid, !request.Validate().Any());
    }

    [Fact]
    public void UnknownByzantineBehaviourIsRejected()
    {
        var request = Runs.Request(Runs.Pbft, byzantine: 1, behavior: "teleport");
        Assert.Contains(request.Validate(), e => e.Contains("teleport"));
    }

    [Fact]
    public void ExplicitPolicyOverridesAreClamped()
    {
        var engine = Runs.Engine(Runs.Request(Runs.Pow, config: new Dictionary<string, object> { ["confirmations"] = 99.0 }));
        Assert.Equal(12, engine.Context.P("confirmations"));
    }

    [Fact]
    public void GeneratedNodesAreSeeded()
    {
        var a = Runs.Engine(Runs.Request(Runs.Pos, seed: 9)).Header.Nodes.Select(n => (n.Stake, n.X, n.Y));
        var b = Runs.Engine(Runs.Request(Runs.Pos, seed: 9)).Header.Nodes.Select(n => (n.Stake, n.X, n.Y));
        Assert.Equal(a, b);
    }
}
