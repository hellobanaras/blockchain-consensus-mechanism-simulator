using System.Reflection;
using System.Text.Json;
using Consensus.Core.Entities;
using Consensus.Core.Enums;
using Consensus.Core.Models;
using Consensus.Core.Repositories;
using Consensus.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Consensus.Core.Tests;

public class AnalyticsServiceTests
{
    private static readonly DateTime Epoch = new(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task ThroughputWeightsPersistedTransactionsByVirtualDuration()
    {
        var fixture = new Fixture();
        fixture.Runs.Add(Run(results: JsonSerializer.Deserialize<Dictionary<string, object>>(
            "{\"transactions\":100,\"virtualSeconds\":10}")!));
        fixture.Runs.Add(Run(results: new() { ["transactions"] = 100L, ["virtualSeconds"] = "100" }));
        var legacy = Run(results: new() { ["transactions"] = 999999, ["virtualSeconds"] = 1 });
        legacy.EngineVersion = null;
        fixture.Runs.Add(legacy);
        fixture.Runs.Add(Run());

        var metric = (await fixture.Service.GetAlgorithmPerformanceAsync())[ConsensusAlgorithm.ProofOfWork];

        Assert.Equal(200d / 110, metric.AverageTransactionThroughput!.Value, 12);
        Assert.Equal(2, metric.ThroughputSampleCount);
        Assert.Equal(4, metric.TotalSimulations);
    }

    [Theory]
    [InlineData(null, "20")]
    [InlineData("10", null)]
    [InlineData("NaN", "20")]
    [InlineData("Infinity", "20")]
    [InlineData("10", "NaN")]
    [InlineData("10", "Infinity")]
    [InlineData("-1", "20")]
    [InlineData("10", "-1")]
    [InlineData("0", "20")]
    public async Task MissingOrInvalidThroughputObservationRemainsUnavailable(string? seconds, string? transactions)
    {
        var fixture = new Fixture();
        var values = new Dictionary<string, object>();
        if (seconds != null) values["virtualSeconds"] = seconds;
        if (transactions != null) values["transactions"] = transactions;
        fixture.Runs.Add(Run(results: values));

        var metric = Assert.Single(await fixture.Service.GetAlgorithmPerformanceAsync()).Value;

        Assert.Null(metric.AverageTransactionThroughput);
        Assert.Equal(0, metric.ThroughputSampleCount);
    }

    [Fact]
    public async Task ObservedZeroTransactionsIsAValidThroughputSample()
    {
        var fixture = new Fixture();
        fixture.Runs.Add(Run(results: new() { ["transactions"] = 0, ["virtualSeconds"] = 10d }));

        var metric = Assert.Single(await fixture.Service.GetAlgorithmPerformanceAsync()).Value;

        Assert.Equal(0d, metric.AverageTransactionThroughput);
        Assert.Equal(1, metric.ThroughputSampleCount);
    }

    [Fact]
    public async Task PhysicalUptimeAndUnmeasuredCompositeScoresRemainNull()
    {
        var fixture = new Fixture();
        var run = Run(results: new() { ["transactions"] = 50, ["virtualSeconds"] = 10 });
        fixture.Runs.Add(run);
        var node = fixture.AddNode(run, "N1");
        node.Status = NodeStatus.Online;
        node.CreatedAt = Epoch.AddDays(-30);
        node.LastSeen = Epoch;
        fixture.Blocks.Add(BlockFor(run, node, 5, 50));

        var summary = await fixture.Service.GenerateAnalyticsSummaryAsync(new() { IncludeTimeSeriesData = false });
        var nodeMetric = Assert.Single(summary.NodeStats).Value;
        var algorithm = Assert.Single(summary.AlgorithmPerformance).Value;

        Assert.Null(nodeMetric.TotalUptime);
        Assert.Null(nodeMetric.EfficiencyScore);
        Assert.Null(algorithm.NetworkEfficiency);
        Assert.Null(algorithm.StabilityScore);
    }

    [Fact]
    public async Task NodeBlockTimesUseConsecutiveObservedIntervals()
    {
        var fixture = new Fixture();
        var run = Run();
        fixture.Runs.Add(run);
        var node = fixture.AddNode(run, "N1");
        fixture.Blocks.AddRange([BlockFor(run, node, 60), BlockFor(run, node, 10), BlockFor(run, node, 30)]);

        var metric = Assert.Single(await fixture.Service.GetWinnerDistributionAsync(run.Id)).Value;

        Assert.Equal(3, metric.BlocksProduced);
        Assert.Equal(25d, metric.AverageBlockTime);
        Assert.Equal(20d, metric.FastestBlockTime);
        Assert.Equal(30d, metric.SlowestBlockTime);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task FewerThanTwoBlocksHasNoBlockTimeObservation(int blocks)
    {
        var fixture = new Fixture();
        var run = Run();
        fixture.Runs.Add(run);
        var node = fixture.AddNode(run, "N1");
        if (blocks == 1) fixture.Blocks.Add(BlockFor(run, node, 10));

        var metric = Assert.Single(await fixture.Service.GetWinnerDistributionAsync(run.Id)).Value;

        Assert.Equal(blocks, metric.BlocksProduced);
        Assert.Null(metric.AverageBlockTime);
        Assert.Null(metric.FastestBlockTime);
        Assert.Null(metric.SlowestBlockTime);
    }

    [Fact]
    public async Task SummaryFiltersApplyToAlgorithmAndTimelineSubsections()
    {
        var fixture = new Fixture();
        var included = Run(ConsensusAlgorithm.PracticalByzantineFaultTolerance, Epoch.AddMinutes(2));
        var otherAlgorithm = Run(ConsensusAlgorithm.ProofOfWork, Epoch.AddMinutes(3));
        var outsideDates = Run(ConsensusAlgorithm.PracticalByzantineFaultTolerance, Epoch.AddHours(2));
        fixture.Runs.AddRange([included, otherAlgorithm, outsideDates]);
        fixture.Blocks.AddRange([
            BlockFor(included, fixture.AddNode(included, "N1"), 3, 7),
            BlockFor(otherAlgorithm, fixture.AddNode(otherAlgorithm, "N1"), 4, 99),
            BlockFor(outsideDates, fixture.AddNode(outsideDates, "N1"), 5, 88)
        ]);

        var summary = await fixture.Service.GenerateAnalyticsSummaryAsync(new()
        {
            StartDate = Epoch,
            EndDate = Epoch.AddMinutes(29),
            TimeBucketMinutes = 15,
            AlgorithmFilter = [ConsensusAlgorithm.PracticalByzantineFaultTolerance.ToString()]
        });

        Assert.Equal(1, summary.TotalSimulations);
        Assert.Equal(1, summary.TotalBlocks);
        Assert.Equal(7, summary.TotalTransactions);
        Assert.Equal(1, summary.TotalNodes);
        var algorithm = Assert.Single(summary.AlgorithmPerformance);
        Assert.Equal(ConsensusAlgorithm.PracticalByzantineFaultTolerance.ToString(), algorithm.Key);
        Assert.Equal(1, algorithm.Value.TotalSimulations);
        Assert.Equal(7, summary.TimeSeriesData.Sum(p => p.TransactionsProcessed));
        Assert.Equal(1, summary.TimeSeriesData.Sum(p => p.BlocksCreated));
        Assert.All(summary.TimeSeriesData.SelectMany(p => p.AlgorithmDistribution.Keys),
            key => Assert.Equal(ConsensusAlgorithm.PracticalByzantineFaultTolerance.ToString(), key));
    }

    [Fact]
    public async Task SameNameNodesFromDifferentRunsKeepTheirOwnIdentity()
    {
        var fixture = new Fixture();
        var first = Run();
        var second = Run();
        fixture.Runs.AddRange([first, second]);
        var firstNode = fixture.AddNode(first, "N1");
        var secondNode = fixture.AddNode(second, "N1");
        fixture.Blocks.AddRange([
            BlockFor(first, firstNode, 10), BlockFor(second, secondNode, 20), BlockFor(second, secondNode, 30)
        ]);

        var summary = await fixture.Service.GenerateAnalyticsSummaryAsync(new() { IncludeTimeSeriesData = false });

        Assert.Equal(2, summary.NodeStats.Count);
        Assert.Equal(1, summary.NodeStats[firstNode.Id.ToString()].BlocksProduced);
        Assert.Equal(2, summary.NodeStats[secondNode.Id.ToString()].BlocksProduced);
        Assert.All(summary.NodeStats.Values, stats => Assert.Equal(1, stats.SimulationsParticipated));
    }

    [Fact]
    public async Task TransactionTotalsUseStoredBlockCountsInTheRunStartCohort()
    {
        var fixture = new Fixture();
        var first = Run(start: Epoch.AddMinutes(5));
        var second = Run(start: Epoch.AddMinutes(20));
        first.TotalTransactions = second.TotalTransactions = 9999;
        first.TransactionsPerBlock = second.TransactionsPerBlock = 200;
        fixture.Runs.AddRange([first, second]);
        var node = fixture.AddNode(first, "N1");
        fixture.Blocks.AddRange([
            BlockFor(first, node, 2400, 2), BlockFor(first, node, 2500, 7),
            BlockFor(second, fixture.AddNode(second, "N1"), 2600, 13)
        ]);

        var summary = await fixture.Service.GenerateAnalyticsSummaryAsync(new()
        {
            StartDate = Epoch, EndDate = Epoch.AddMinutes(29), TimeBucketMinutes = 15
        });
        var timeline = await fixture.Service.GetTimeSeriesDataAsync(Epoch, Epoch.AddMinutes(29), 15);

        Assert.Equal(22, summary.TotalTransactions);
        Assert.Equal(22d / 3, summary.AverageTransactionsPerBlock, 12);
        Assert.Equal([9, 13], timeline.Select(p => p.TransactionsProcessed).ToArray());
        Assert.Equal([2, 1], timeline.Select(p => p.BlocksCreated).ToArray());
        Assert.Equal([9, 13], summary.TimeSeriesData.Select(p => p.TransactionsProcessed).ToArray());
    }

    [Fact]
    public async Task WallClockBlockRateMatchesOnlyCompletedRunsInBothNumeratorAndDenominator()
    {
        var fixture = new Fixture();
        var completed = Run();
        completed.CompletedAt = completed.StartedAt!.Value.AddSeconds(10);
        var running = Run();
        running.Status = SimulationStatus.Running;
        var stopped = Run();
        stopped.Status = SimulationStatus.Stopped;
        var invalidDuration = Run();
        invalidDuration.CompletedAt = invalidDuration.StartedAt;
        fixture.Runs.AddRange([completed, running, stopped, invalidDuration]);
        foreach (var run in fixture.Runs)
        {
            var node = fixture.AddNode(run, "N1");
            fixture.Blocks.AddRange([BlockFor(run, node, 1), BlockFor(run, node, 2)]);
        }

        var metric = Assert.Single(await fixture.Service.GetAlgorithmPerformanceAsync()).Value;

        Assert.Equal(0.2, metric.AverageBlockRate, 12);
        Assert.Equal(10d, metric.AverageSimulationDuration);
        Assert.Equal(10d, metric.TotalComputingTime);
    }

    private static SimulationRun Run(ConsensusAlgorithm algorithm = ConsensusAlgorithm.ProofOfWork,
        DateTime? start = null, Dictionary<string, object>? results = null) => new()
    {
        Id = Guid.NewGuid(), Name = "Recorded fixture", ConsensusAlgorithm = algorithm,
        Status = SimulationStatus.Completed, EngineVersion = "theatre-v2", Results = results,
        StartedAt = start ?? Epoch, CompletedAt = (start ?? Epoch).AddMinutes(1)
    };

    private static Block BlockFor(SimulationRun run, Node node, int seconds, int transactions = 1) => new()
    {
        Id = Guid.NewGuid(), SimulationRunId = run.Id, ProposerId = node.Id,
        Timestamp = Epoch.AddSeconds(seconds), TransactionCount = transactions, IsCanonical = true
    };

    private sealed class Fixture
    {
        public List<SimulationRun> Runs { get; } = [];
        public List<Node> Nodes { get; } = [];
        public List<Block> Blocks { get; } = [];
        public AnalyticsService Service { get; }

        public Fixture()
        {
            Service = new AnalyticsService(
                Repository<ISimulationRunRepository>((method, _) => method.Name == "GetAllAsync"
                    ? Task.FromResult<IEnumerable<SimulationRun>>(Runs) : throw Unexpected(method)),
                Repository<IBlockRepository>((method, args) => method.Name == "GetBySimulationRunAsync"
                    ? Task.FromResult(Blocks.Where(b => b.SimulationRunId == (Guid)args[0]! && b.IsCanonical)) : throw Unexpected(method)),
                Repository<INodeRepository>((method, args) => method.Name == "GetBySimulationRunAsync"
                    ? Task.FromResult(Nodes.Where(n => n.SimulationRunId == (Guid)args[0]!)) : throw Unexpected(method)),
                Repository<IConsensusRoundRepository>((method, _) => method.Name == "GetBySimulationRunAsync"
                    ? Task.FromResult<IEnumerable<ConsensusRound>>([]) : throw Unexpected(method)),
                Repository<IEventLogRepository>((method, _) => throw Unexpected(method)),
                NullLogger<AnalyticsService>.Instance);
        }

        public Node AddNode(SimulationRun run, string name)
        {
            var node = new Node { Id = Guid.NewGuid(), SimulationRunId = run.Id, Name = name };
            Nodes.Add(node);
            return node;
        }
    }

    private static T Repository<T>(Func<MethodInfo, object?[], object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, RepositoryProxy>();
        ((RepositoryProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    private static Exception Unexpected(MethodInfo method) => new InvalidOperationException($"Unexpected repository call: {method.Name}");

    public class RepositoryProxy : DispatchProxy
    {
        public Func<MethodInfo, object?[], object?> Handler { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Handler(targetMethod!, args ?? []);
    }
}
