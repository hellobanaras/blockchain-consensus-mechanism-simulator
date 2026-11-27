using Consensus.Core.Analytics;

namespace Consensus.Core.Tests;

public class SuitabilityTests
{
    private const string Header = "protocol,throughputTpsMean,finalityLagP95Mean,successRateMean,messagesPerBlockMean,flCoordinationMsMean,flRoundMsMean\n";

    [Fact]
    public void DominantMeasuredProtocolRanksFirstWithKnownWeights()
    {
        var scores = Score("Slow,5,100,0.8,30,,\nFast,10,50,1,10,,\n");
        Assert.Equal("Fast", scores[0].Protocol);
        Assert.Equal(1, scores[0].Total!.Value, 10);
        Assert.Equal(0, scores[1].Total!.Value, 10);
        Assert.Equal(0.9, scores[0].EvidenceCoverage, 10);
        Assert.Equal(1, scores[0].Axes.Sum(a => a.EffectiveWeight), 10);
    }

    [Fact]
    public void MissingMetricIsExcludedForAllCandidatesInsteadOfRewardingMissingData()
    {
        var scores = Score("Missing,10,,1,10,,\nMeasured,10,50,1,10,,\n");
        Assert.All(scores, s => Assert.Null(s.Axes.Single(a => a.Key == "finality").Normalized));
        Assert.All(scores, s => Assert.Equal(0.75, s.EvidenceCoverage, 10));
        Assert.Equal(scores[0].Total, scores[1].Total);
    }

    [Theory]
    [InlineData("")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-1")]
    [InlineData("0")]
    public void InvalidOrUnobservedFinalityIsUnavailable(string finality)
    {
        var score = Assert.Single(Score($"One,10,{finality},1,10,,\n"));
        Assert.Null(score.Axes.Single(a => a.Key == "finality").RawValue);
    }

    [Fact]
    public void CadenceProxyDoesNotBecomeFlCoordinationEvidence()
    {
        var scores = ProtocolSuitability.ScoreFromCsvRows(ProtocolSuitability.ParseSummaryCsv(Header + "A,10,50,1,10,,5000\n"), SuitabilityPreset.FlCoordination);
        var score = Assert.Single(scores);
        Assert.Equal(0.65, score.EvidenceCoverage, 10);
        Assert.Null(score.Axes.Single(a => a.Key == "flCoordination").Normalized);
    }

    [Fact]
    public void NoEvidenceHasNoScoreAndQuotedCsvFieldsRoundTrip()
    {
        var score = Assert.Single(Score("\"A, quoted\",,,,,,\n"));
        Assert.Equal("A, quoted", score.Protocol);
        Assert.Null(score.Total);
        Assert.Equal(0, score.EvidenceCoverage);
    }

    [Fact]
    public void GenuineZeroSuccessRemainsMeasuredAndIsNotRewarded()
    {
        var score = Assert.Single(Score("Halted,0,,0,0,,\n"));
        Assert.Equal(0, score.Axes.Single(a => a.Key == "success").Normalized);
        Assert.Equal(0, score.Axes.Single(a => a.Key == "throughput").Normalized);
    }

    private static IReadOnlyList<SuitabilityScore> Score(string rows) => ProtocolSuitability.ScoreFromCsvRows(
        ProtocolSuitability.ParseSummaryCsv(Header + rows), SuitabilityPreset.HighThroughputLedger);
}
