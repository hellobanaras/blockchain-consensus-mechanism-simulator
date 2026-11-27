using System.Globalization;
using System.Text.Json;
using Consensus.Core.Analytics;
using Consensus.Core.Entities;
using Consensus.Core.Enums;
using Consensus.Core.Repositories;
using Consensus.Core.Models;
using Microsoft.Extensions.Logging;

namespace Consensus.Core.Services;

/// <summary>
/// Service for generating analytics and metrics from simulation data
/// </summary>
public interface IAnalyticsService
{
    /// <summary>
    /// Generate comprehensive analytics summary
    /// </summary>
    Task<AnalyticsSummary> GenerateAnalyticsSummaryAsync(AnalyticsRequest? request = null);

    /// <summary>
    /// Get winner distribution for a specific simulation
    /// </summary>
    Task<Dictionary<string, NodeWinnerStats>> GetWinnerDistributionAsync(Guid simulationId);

    /// <summary>
    /// Get performance metrics by consensus algorithm
    /// </summary>
    Task<Dictionary<ConsensusAlgorithm, AlgorithmPerformanceMetrics>> GetAlgorithmPerformanceAsync();

    /// <summary>
    /// Get time-series data for charts
    /// </summary>
    Task<List<TimeSeriesDataPoint>> GetTimeSeriesDataAsync(DateTime startDate, DateTime endDate, int bucketMinutes = 30);

    /// <summary>
    /// Export analytics data in various formats (CSV, JSON, etc.)
    /// </summary>
    Task<byte[]> ExportAnalyticsAsync(AnalyticsRequest request, string format);

    /// <summary>
    /// Count of blocks proposed by each node in the given simulation. Powers the
    /// SimulationDashboard donut and leader-fairness analytics.
    /// </summary>
    Task<LeaderDistribution> GetLeaderDistributionAsync(Guid simulationId);

    /// <summary>
    /// Ordered round-by-round duration series for the given simulation.
    /// </summary>
    Task<List<RoundDurationPoint>> GetRoundDurationSeriesAsync(Guid simulationId);

    /// <summary>
    /// Block creation timeline for the given simulation, with proposer names
    /// pre-resolved so chart components don't need a second Node lookup.
    /// </summary>
    Task<List<BlockTimelinePoint>> GetBlockTimelineAsync(Guid simulationId);

    /// <summary>
    /// Cross-protocol comparison rows aggregated across every completed run.
    /// Powers PerformanceBaselines.
    /// </summary>
    Task<List<ProtocolComparisonPoint>> GetProtocolComparisonAsync();

    /// <summary>
    /// Most-recently-completed simulation for the given protocol, or null if
    /// none exist. Protocol-specific chart components use this to anchor their
    /// round-duration / leader-distribution renders on real data without
    /// requiring the parent page to pass a simulation ID.
    /// </summary>
    Task<Guid?> GetLatestSimulationByProtocolAsync(ConsensusAlgorithm protocol);
}

/// <summary>
/// Implementation of analytics service for generating comprehensive simulation metrics
/// </summary>
public class AnalyticsService : IAnalyticsService
{
    private readonly ISimulationRunRepository _simulationRunRepository;
    private readonly IBlockRepository _blockRepository;
    private readonly INodeRepository _nodeRepository;
    private readonly IConsensusRoundRepository _consensusRoundRepository;
    private readonly IEventLogRepository _eventLogRepository;
    private readonly ILogger<AnalyticsService> _logger;

    public AnalyticsService(
        ISimulationRunRepository simulationRunRepository,
        IBlockRepository blockRepository,
        INodeRepository nodeRepository,
        IConsensusRoundRepository consensusRoundRepository,
        IEventLogRepository eventLogRepository,
        ILogger<AnalyticsService> logger)
    {
        _simulationRunRepository = simulationRunRepository;
        _blockRepository = blockRepository;
        _nodeRepository = nodeRepository;
        _consensusRoundRepository = consensusRoundRepository;
        _eventLogRepository = eventLogRepository;
        _logger = logger;
    }

    public async Task<AnalyticsSummary> GenerateAnalyticsSummaryAsync(AnalyticsRequest? request = null)
    {
        request ??= new AnalyticsRequest();
        
        _logger.LogInformation("Generating analytics summary for request {@Request}", request);

        // Get simulation data
        var simulations = await GetFilteredSimulationsAsync(request);
        
        // Filter simulations by optional criteria
        if (request.AlgorithmFilter?.Any() == true)
        {
            simulations = simulations.Where(s => request.AlgorithmFilter.Contains(s.ConsensusAlgorithm.ToString())).ToList();
        }

        // Get metrics
        var totalBlocks = await CountBlocksBySimulationsAsync(simulations);
        var totalNodes = 0;
        var totalRounds = 0L;

        foreach (var sim in simulations)
        {
            var nodes = await _nodeRepository.GetBySimulationRunAsync(sim.Id);
            totalNodes += nodes.Count();
            var rounds = await _consensusRoundRepository.GetBySimulationRunAsync(sim.Id);
            totalRounds += rounds.Count();
        }

        // Guard every aggregation against empty inputs — when the DB only
        // contains Running simulations (no CompletedAt), the duration filter
        // returns an empty enumerable and `.Average()` previously threw
        // "Sequence contains no elements", surfacing as 500 on /api/Analytics
        // and 409 on /performance-baselines + /finality-health.
        var completedSims = simulations.Where(s => s.Status == SimulationStatus.Completed && s.StartedAt.HasValue && s.CompletedAt > s.StartedAt).ToList();
        var simulationsList = simulations.ToList();
        var summary = new AnalyticsSummary
        {
            TotalSimulations = simulationsList.Count,
            TotalRounds = totalRounds,
            TotalBlocks = totalBlocks,
            TotalTransactions = await GetTransactionsInPeriod(simulations),
            TotalNodes = totalNodes,
            AverageBlocksPerSimulation = simulationsList.Count > 0 ? (double)totalBlocks / simulationsList.Count : 0,
            AverageSimulationDuration = completedSims.Count > 0
                ? completedSims.Average(s => (s.CompletedAt!.Value - s.StartedAt!.Value).TotalSeconds)
                : 0,
            StartDate = request.StartDate
                ?? (simulationsList.Count > 0 ? simulationsList.Min(s => s.StartedAt) : null)
                ?? DateTime.UtcNow.AddDays(-30),
            EndDate = request.EndDate
                ?? (simulationsList.Count > 0 ? simulationsList.Max(s => s.CompletedAt) : null)
                ?? DateTime.UtcNow
        };

        summary.AverageTransactionsPerBlock = totalBlocks > 0 ? (double)summary.TotalTransactions / totalBlocks : 0;

        // Calculate additional metrics
        summary.StatusDistribution = GetStatusDistribution(simulations);
        summary.MostUsedAlgorithm = GetMostUsedAlgorithm(simulations);
        summary.BestPerformingAlgorithm = GetBestPerformingAlgorithm(simulations);

        // Add node statistics if requested
        if (request.IncludeNodeStats)
        {
            summary.NodeStats = await GetAllNodeStatsAsync(simulations);
        }

        // Add algorithm performance
        summary.AlgorithmPerformance = (await GetAlgorithmPerformanceAsync(simulations))
            .ToDictionary(kvp => kvp.Key.ToString(), kvp => kvp.Value);

        // Add time series data if requested
        if (request.IncludeTimeSeriesData)
        {
            summary.TimeSeriesData = await GetTimeSeriesDataAsync(
                summary.StartDate, 
                summary.EndDate, 
                request.TimeBucketMinutes, simulations);
        }

        return summary;
    }

    public async Task<Dictionary<string, NodeWinnerStats>> GetWinnerDistributionAsync(Guid simulationId)
    {
        _logger.LogInformation("Getting winner distribution for simulation {SimulationId}", simulationId);
        
        var nodes = await _nodeRepository.GetBySimulationRunAsync(simulationId);
        var blocks = (await _blockRepository.GetBySimulationRunAsync(simulationId)).ToList();
        var nodeStats = new Dictionary<string, NodeWinnerStats>();
        foreach (var node in nodes)
        {
            var nodeBlocks = blocks.Where(b => b.ProposerId == node.Id).OrderBy(b => b.Timestamp).ToList();
            var intervals = nodeBlocks.Zip(nodeBlocks.Skip(1), (previous, next) => (next.Timestamp - previous.Timestamp).TotalSeconds).ToList();
            nodeStats[node.Name] = new NodeWinnerStats
            {
                NodeId = node.Id.ToString(),
                BlocksProduced = nodeBlocks.Count,
                WinRate = blocks.Count > 0 ? (double)nodeBlocks.Count / blocks.Count * 100 : 0,
                AverageBlockTime = intervals.Count > 0 ? intervals.Average() : null,
                FastestBlockTime = intervals.Count > 0 ? intervals.Min() : null,
                SlowestBlockTime = intervals.Count > 0 ? intervals.Max() : null,
                SimulationsParticipated = 1,
                AverageBlocksPerSimulation = nodeBlocks.Count,
                TotalUptime = null,
                EfficiencyScore = null
            };
        }

        // Calculate performance rankings
        var sortedStats = nodeStats.Values.OrderByDescending(s => s.WinRate).ToList();
        for (int i = 0; i < sortedStats.Count; i++)
        {
            sortedStats[i].PerformanceRank = i + 1;
        }
        
        return nodeStats;
    }

    public async Task<Dictionary<ConsensusAlgorithm, AlgorithmPerformanceMetrics>> GetAlgorithmPerformanceAsync()
    {
        _logger.LogInformation("Getting algorithm performance metrics");
        
        return await GetAlgorithmPerformanceAsync(await _simulationRunRepository.GetAllAsync());
    }

    private async Task<Dictionary<ConsensusAlgorithm, AlgorithmPerformanceMetrics>> GetAlgorithmPerformanceAsync(IEnumerable<SimulationRun> simulations)
    {
        var algorithmGroups = simulations.GroupBy(s => s.ConsensusAlgorithm);
        
        var performanceMetrics = new Dictionary<ConsensusAlgorithm, AlgorithmPerformanceMetrics>();
        
        foreach (var group in algorithmGroups)
        {
            var sims = group.ToList();

            // Aggregate blocks across all sims in this algorithm group.
            // Used for leader-distribution fairness (Gini, entropy) and inter-block latency percentiles.
            var allBlocks = new List<Block>();
            foreach (var sim in sims)
            {
                var blocks = await _blockRepository.GetBySimulationRunAsync(sim.Id);
                allBlocks.AddRange(blocks);
            }

            var leaderCounts = allBlocks
                .Where(b => b.ProposerId.HasValue)
                .GroupBy(b => b.ProposerId!.Value)
                .Select(g => g.Count())
                .ToList();

            var interBlockMs = new List<double>();
            foreach (var simBlocks in allBlocks.GroupBy(b => b.SimulationRunId))
            {
                var ordered = simBlocks.OrderBy(b => b.Timestamp).ToList();
                for (int i = 1; i < ordered.Count; i++)
                {
                    interBlockMs.Add((ordered[i].Timestamp - ordered[i - 1].Timestamp).TotalMilliseconds);
                }
            }

            // Per-algo aggregation needs the same empty-guard treatment as
            // the summary path above. When every sim of an algorithm is still
            // Running (no CompletedAt), the duration filter is empty and
            // .Average() throws; that bubble surfaced as the 500 / 409 on
            // the analytics + baselines + finality pages.
            var completedAlgoSims = sims.Where(s => s.Status == SimulationStatus.Completed && s.StartedAt.HasValue && s.CompletedAt > s.StartedAt).ToList();
            var metrics = new AlgorithmPerformanceMetrics
            {
                AlgorithmName = group.Key.ToString(),
                TotalSimulations = sims.Count,
                AverageBlocksPerSimulation = await GetAverageBlocksForSimulations(sims),
                AverageSimulationDuration = completedAlgoSims.Count > 0
                    ? completedAlgoSims.Average(s => (s.CompletedAt!.Value - s.StartedAt!.Value).TotalSeconds)
                    : 0,
                AverageBlockRate = await GetAverageBlockRate(sims),
                AverageTransactionThroughput = GetAverageThroughput(sims),
                ThroughputSampleCount = sims.Count(HasThroughputObservation),
                SuccessRate = sims.Any() ? (double)sims.Count(s => s.Status == SimulationStatus.Completed) / sims.Count * 100 : 0,
                TotalComputingTime = completedAlgoSims.Sum(s => (s.CompletedAt!.Value - s.StartedAt!.Value).TotalSeconds),
                AverageNodesPerSimulation = await GetAverageNodesForSimulations(sims),
                NetworkEfficiency = null,
                StabilityScore = null,
                LeaderGini = FairnessMetrics.ComputeGini(leaderCounts),
                LeaderEntropy = FairnessMetrics.ComputeShannonEntropy(leaderCounts),
                P95BlockTimeMs = FairnessMetrics.Percentile(interBlockMs, 95),
                P99BlockTimeMs = FairnessMetrics.Percentile(interBlockMs, 99)
            };

            performanceMetrics[group.Key] = metrics;
        }

        return performanceMetrics;
    }

    public async Task<List<TimeSeriesDataPoint>> GetTimeSeriesDataAsync(DateTime startDate, DateTime endDate, int bucketMinutes = 30)
    {
        _logger.LogInformation("Getting time-series data from {StartDate} to {EndDate} with {BucketMinutes} minute buckets",
            startDate, endDate, bucketMinutes);
        
        return await GetTimeSeriesDataAsync(startDate, endDate, bucketMinutes, await GetSimulationsByDateRangeAsync(startDate, endDate));
    }

    private async Task<List<TimeSeriesDataPoint>> GetTimeSeriesDataAsync(DateTime startDate, DateTime endDate, int bucketMinutes, IEnumerable<SimulationRun> simulations)
    {
        if (bucketMinutes <= 0) throw new ArgumentOutOfRangeException(nameof(bucketMinutes));
        if (endDate < startDate) throw new ArgumentException("End date must not precede start date.");
        var bucketSize = TimeSpan.FromMinutes(bucketMinutes);
        var dataPoints = new List<TimeSeriesDataPoint>();
        
        var currentTime = startDate;
        while (currentTime <= endDate)
        {
            var bucketEnd = currentTime.Add(bucketSize);
            var bucketSims = simulations.Where(s => s.StartedAt >= currentTime && s.StartedAt < bucketEnd).ToList();
            
            var dataPoint = new TimeSeriesDataPoint
            {
                Timestamp = currentTime,
                ActiveSimulations = bucketSims.Count(s => s.Status == SimulationStatus.Running),
                BlocksCreated = await GetBlocksCreatedInPeriod(bucketSims),
                TransactionsProcessed = await GetTransactionsInPeriod(bucketSims),
                AverageBlockRate = await GetAverageBlockRateForPeriod(bucketSims),
                ActiveNodes = await GetActiveNodesInPeriod(bucketSims),
                AlgorithmDistribution = GetAlgorithmDistributionForPeriod(bucketSims)
            };
            
            dataPoints.Add(dataPoint);
            currentTime = bucketEnd;
        }
        
        return dataPoints;
    }

    public async Task<byte[]> ExportAnalyticsAsync(AnalyticsRequest request, string format)
    {
        _logger.LogInformation("Exporting analytics data in {Format} format", format);
        
        var summary = await GenerateAnalyticsSummaryAsync(request);
        
        return format.ToLower() switch
        {
            "csv" => ExportToCsv(summary),
            "json" => ExportToJson(summary),
            _ => throw new ArgumentException($"Unsupported export format: {format}")
        };
    }

    // Helper methods
    private async Task<IEnumerable<SimulationRun>> GetFilteredSimulationsAsync(AnalyticsRequest request)
    {
        var allSims = await _simulationRunRepository.GetAllAsync();
        
        if (request.StartDate.HasValue || request.EndDate.HasValue)
        {
            allSims = allSims.Where(s => 
                (!request.StartDate.HasValue || s.StartedAt >= request.StartDate.Value) &&
                (!request.EndDate.HasValue || s.StartedAt <= request.EndDate.Value));
        }
        
        if (request.MinSimulationDuration.HasValue)
        {
            allSims = allSims.Where(s => s.CompletedAt.HasValue && s.StartedAt.HasValue && 
                (s.CompletedAt.Value - s.StartedAt.Value).TotalSeconds >= request.MinSimulationDuration.Value);
        }
        
        return allSims.ToList();
    }

    private async Task<Dictionary<string, NodeWinnerStats>> GetAllNodeStatsAsync(IEnumerable<SimulationRun> simulations)
    {
        var allStats = new Dictionary<string, NodeWinnerStats>();
        foreach (var sim in simulations)
            foreach (var stats in (await GetWinnerDistributionAsync(sim.Id)).Values)
                allStats[stats.NodeId] = stats;
        var totalBlocks = allStats.Values.Sum(s => s.BlocksProduced);
        var ranked = allStats.Values.OrderByDescending(s => s.BlocksProduced).ThenBy(s => s.NodeId, StringComparer.Ordinal).ToList();
        for (var i = 0; i < ranked.Count; i++)
        {
            ranked[i].WinRate = totalBlocks > 0 ? (double)ranked[i].BlocksProduced / totalBlocks * 100 : 0;
            ranked[i].PerformanceRank = i + 1;
        }
        return allStats;
    }

    private async Task<long> CountBlocksBySimulationsAsync(IEnumerable<SimulationRun> simulations)
    {
        long totalBlocks = 0;
        
        foreach (var sim in simulations)
        {
            var blocks = await _blockRepository.GetBySimulationRunAsync(sim.Id);
            totalBlocks += blocks.Count();
        }
        
        return totalBlocks;
    }

    private Dictionary<string, int> GetStatusDistribution(IEnumerable<SimulationRun> simulations)
    {
        return simulations
            .GroupBy(s => s.Status.ToString())
            .ToDictionary(g => g.Key, g => g.Count());
    }

    private string? GetMostUsedAlgorithm(IEnumerable<SimulationRun> simulations)
    {
        return simulations
            .GroupBy(s => s.ConsensusAlgorithm.ToString())
            .OrderByDescending(g => g.Count())
            .FirstOrDefault()?.Key;
    }

    private string? GetBestPerformingAlgorithm(IEnumerable<SimulationRun> simulations)
    {
        // Simple heuristic: algorithm with highest completion rate
        return simulations
            .GroupBy(s => s.ConsensusAlgorithm.ToString())
            .Where(g => g.Any())
            .OrderByDescending(g => (double)g.Count(s => s.Status == SimulationStatus.Completed) / g.Count())
            .FirstOrDefault()?.Key;
    }

    private async Task<IEnumerable<SimulationRun>> GetSimulationsByDateRangeAsync(DateTime startDate, DateTime endDate)
    {
        var allSims = await _simulationRunRepository.GetAllAsync();
        return allSims.Where(s => s.StartedAt >= startDate && s.StartedAt <= endDate);
    }

    private async Task<double> GetAverageBlocksForSimulations(IEnumerable<SimulationRun> simulations)
    {
        if (!simulations.Any()) return 0;
        
        var totalBlocks = await CountBlocksBySimulationsAsync(simulations);
        return (double)totalBlocks / simulations.Count();
    }

    private async Task<double> GetAverageBlockRate(IEnumerable<SimulationRun> simulations)
    {
        // Match numerator and denominator to completed observations only. This is
        // wall-clock playback performance, not network throughput.
        var completed = simulations.Where(s => s.Status == SimulationStatus.Completed && s.StartedAt.HasValue && s.CompletedAt > s.StartedAt).ToList();
        var totalSeconds = completed.Sum(s => (s.CompletedAt!.Value - s.StartedAt!.Value).TotalSeconds);
        return totalSeconds > 0 ? await CountBlocksBySimulationsAsync(completed) / totalSeconds : 0;
    }

    private static double? ReadMetric(SimulationRun simulation, string key)
    {
        if (simulation.EngineVersion?.StartsWith("theatre-", StringComparison.Ordinal) != true
            || simulation.Results == null || !simulation.Results.TryGetValue(key, out var raw)) return null;
        var text = raw is JsonElement element
            ? element.ValueKind is JsonValueKind.Number or JsonValueKind.String ? element.ToString() : null
            : Convert.ToString(raw, CultureInfo.InvariantCulture);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && double.IsFinite(value) && value >= 0 ? value : null;
    }

    private static bool HasThroughputObservation(SimulationRun simulation) =>
        ReadMetric(simulation, "virtualSeconds") > 0 && ReadMetric(simulation, "transactions").HasValue;

    private static double? GetAverageThroughput(IEnumerable<SimulationRun> simulations)
    {
        var measured = simulations.Where(HasThroughputObservation).ToList();
        return measured.Count > 0
            ? measured.Sum(s => ReadMetric(s, "transactions")!.Value) / measured.Sum(s => ReadMetric(s, "virtualSeconds")!.Value)
            : null;
    }

    private async Task<double> GetAverageNodesForSimulations(IEnumerable<SimulationRun> simulations)
    {
        if (!simulations.Any()) return 0;
        
        var totalNodes = 0;
        foreach (var sim in simulations)
        {
            var nodes = await _nodeRepository.GetBySimulationRunAsync(sim.Id);
            totalNodes += nodes.Count();
        }
        
        return (double)totalNodes / simulations.Count();
    }

    private async Task<int> GetBlocksCreatedInPeriod(IEnumerable<SimulationRun> simulations)
    {
        return (int)await CountBlocksBySimulationsAsync(simulations);
    }

    private async Task<int> GetTransactionsInPeriod(IEnumerable<SimulationRun> simulations)
    {
        var transactions = 0;
        foreach (var simulation in simulations)
            transactions = checked(transactions + (await _blockRepository.GetBySimulationRunAsync(simulation.Id)).Sum(b => b.TransactionCount));
        return transactions;
    }

    private async Task<double> GetAverageBlockRateForPeriod(IEnumerable<SimulationRun> simulations)
    {
        return await GetAverageBlockRate(simulations);
    }

    private async Task<int> GetActiveNodesInPeriod(IEnumerable<SimulationRun> simulations)
    {
        var totalNodes = 0;
        foreach (var sim in simulations)
        {
            var nodes = await _nodeRepository.GetBySimulationRunAsync(sim.Id);
            totalNodes += nodes.Count();
        }
        
        return totalNodes;
    }

    private Dictionary<string, int> GetAlgorithmDistributionForPeriod(IEnumerable<SimulationRun> simulations)
    {
        return simulations
            .GroupBy(s => s.ConsensusAlgorithm.ToString())
            .ToDictionary(g => g.Key, g => g.Count());
    }

    private byte[] ExportToCsv(AnalyticsSummary summary)
    {
        static string Cell(object? value) => "\"" + Convert.ToString(value, CultureInfo.InvariantCulture)?.Replace("\"", "\"\"") + "\"";
        var csv = $"DataBasis,{Cell(summary.DataBasis)}\n";
        csv += $"TotalSimulations,{summary.TotalSimulations}\n";
        csv += $"TotalBlocks,{summary.TotalBlocks}\n";
        csv += $"TotalTransactions,{summary.TotalTransactions}\n";
        csv += $"AverageBlocksPerSimulation,{Cell(summary.AverageBlocksPerSimulation)}\n";
        csv += $"AverageSimulationDuration,{Cell(summary.AverageSimulationDuration)}\n";
        
        if (summary.NodeStats?.Any() == true)
        {
            csv += "\nNode Statistics:\n";
            csv += "NodeId,BlocksProduced,WinRate\n";
            foreach (var kvp in summary.NodeStats)
            {
                csv += $"{Cell(kvp.Key)},{kvp.Value.BlocksProduced},{Cell(kvp.Value.WinRate)}\n";
            }
        }
        
        return System.Text.Encoding.UTF8.GetBytes(csv);
    }

    private byte[] ExportToJson(AnalyticsSummary summary)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(summary, new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true
        });
        return System.Text.Encoding.UTF8.GetBytes(json);
    }

    // ─── Chart-shaped data methods (Phase-4 charts migration) ─────────────────
    // These hydrate the inputs that MudChart and the per-protocol analytics
    // components want directly, so the chart pipeline doesn't have to re-derive
    // the same proposer counts / round durations / timelines on every render.

    public async Task<LeaderDistribution> GetLeaderDistributionAsync(Guid simulationId)
    {
        var blocks = (await _blockRepository.GetBySimulationRunAsync(simulationId)).ToList();
        var nodes = (await _nodeRepository.GetBySimulationRunAsync(simulationId)).ToDictionary(n => n.Id, n => n.Name);
        var counts = blocks
            .Where(b => b.ProposerId.HasValue)
            .GroupBy(b => b.ProposerId!.Value)
            .ToDictionary(
                g => nodes.TryGetValue(g.Key, out var name) ? name : g.Key.ToString("N").Substring(0, 8),
                g => g.Count());
        return new LeaderDistribution(counts);
    }

    public async Task<List<RoundDurationPoint>> GetRoundDurationSeriesAsync(Guid simulationId)
    {
        var rounds = await _consensusRoundRepository.GetBySimulationRunAsync(simulationId);
        return rounds
            .Where(r => r.StartedAt != default && r.CompletedAt.HasValue)
            .OrderBy(r => r.RoundNumber)
            .Select(r => new RoundDurationPoint(
                r.RoundNumber,
                (r.CompletedAt!.Value - r.StartedAt).TotalMilliseconds))
            .ToList();
    }

    public async Task<List<BlockTimelinePoint>> GetBlockTimelineAsync(Guid simulationId)
    {
        var blocks = (await _blockRepository.GetBySimulationRunAsync(simulationId)).ToList();
        var nodes = (await _nodeRepository.GetBySimulationRunAsync(simulationId)).ToDictionary(n => n.Id, n => n.Name);
        return blocks
            .OrderBy(b => b.Timestamp)
            .Select(b => new BlockTimelinePoint(
                b.Timestamp,
                b.BlockNumber,
                b.ProposerId,
                b.ProposerId.HasValue && nodes.TryGetValue(b.ProposerId.Value, out var name)
                    ? name
                    : "(unknown)"))
            .ToList();
    }

    public async Task<List<ProtocolComparisonPoint>> GetProtocolComparisonAsync()
    {
        var perAlgo = await GetAlgorithmPerformanceAsync();
        return perAlgo.Select(kvp => new ProtocolComparisonPoint(
                Protocol: kvp.Key,
                MeanBlockTimeMs: kvp.Value.AverageBlockRate > 0 ? 1000.0 / kvp.Value.AverageBlockRate : 0,
                P95BlockTimeMs: kvp.Value.P95BlockTimeMs,
                P99BlockTimeMs: kvp.Value.P99BlockTimeMs,
                LeaderGini: kvp.Value.LeaderGini,
                LeaderEntropy: kvp.Value.LeaderEntropy,
                SuccessRate: kvp.Value.SuccessRate,
                TotalSimulations: kvp.Value.TotalSimulations))
            .OrderBy(p => p.Protocol.ToString())
            .ToList();
    }

    public async Task<Guid?> GetLatestSimulationByProtocolAsync(ConsensusAlgorithm protocol)
    {
        var sims = await _simulationRunRepository.GetByAlgorithmAsync(protocol);
        // Prefer Completed → Running → anything else; within each tier take the
        // most recent StartedAt so the chart reflects the freshest real run.
        var best = sims
            .OrderBy(s => s.Status == SimulationStatus.Completed ? 0
                       : s.Status == SimulationStatus.Running ? 1
                       : 2)
            .ThenByDescending(s => s.StartedAt ?? DateTime.MinValue)
            .FirstOrDefault();
        return best?.Id;
    }
}