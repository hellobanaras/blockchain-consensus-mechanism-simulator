using System.Text.Json;
using Consensus.Web.Services;

namespace Consensus.Core.Tests;

public class ObservedMetricValuesTests
{
    [Fact]
    public void MissingAndNonFiniteMetricsRemainUnavailable()
    {
        Dictionary<string, object> metrics = new() { ["throughputTps"] = double.NaN, ["successRate"] = double.PositiveInfinity };
        Assert.Null(ObservedMetricValues.Read(null, "throughputTps"));
        Assert.Equal("Unavailable", ObservedMetricValues.Format(metrics, "throughputTps"));
        Assert.Null(ObservedMetricValues.Read(metrics, "successRate"));
        Assert.Null(ObservedMetricValues.Read(metrics, "memoryUsage"));
    }
    [Fact]
    public void ZeroCountsAreObservedButUnobservedLatencyAndFairnessAreNot()
    {
        Dictionary<string, object> metrics = new() { ["rounds"] = 3, ["successfulRounds"] = 0, ["blocks"] = 0,
            ["finalizedHeight"] = 0, ["finalityLagP95"] = 0, ["commitLatencyP95"] = 0, ["leaderGini"] = 0,
            ["messagesPerBlock"] = 34, ["successRate"] = 0 };
        Assert.Equal("0.0 %", ObservedMetricValues.Format(metrics, "successRate", "%"));
        Assert.Equal(3, ObservedMetricValues.Read(metrics, "rounds"));
        foreach (var key in new[] { "finalityLagP95", "commitLatencyP95", "leaderGini", "messagesPerBlock" })
            Assert.Null(ObservedMetricValues.Read(metrics, key));
    }
    [Fact]
    public void PersistedJsonNumbersAndRuntimeNumbersHaveTheSameMeaning()
    {
        using var json = JsonDocument.Parse("{\"finalizedHeight\":3,\"finalityLagP95\":125.5,\"blocks\":4,\"leaderGini\":0}");
        var metrics = json.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value.Clone());
        Assert.Equal("125.5 ms", ObservedMetricValues.Format(metrics, "finalityLagP95", "ms"));
        Assert.Equal(0, ObservedMetricValues.Read(metrics, "leaderGini"));
    }
}
