namespace Consensus.Core.Models;

/// <summary>
/// Request model for analytics queries with filtering and configuration options
/// </summary>
public class AnalyticsRequest
{
    /// <summary>
    /// Start date for the analytics period (optional, defaults to beginning of data)
    /// </summary>
    public DateTime? StartDate { get; set; }

    /// <summary>
    /// End date for the analytics period (optional, defaults to current time)
    /// </summary>
    public DateTime? EndDate { get; set; }

    /// <summary>
    /// Include detailed node statistics in the response
    /// </summary>
    public bool IncludeNodeStats { get; set; } = true;

    /// <summary>
    /// Include time-series data for charting
    /// </summary>
    public bool IncludeTimeSeriesData { get; set; } = true;

    /// <summary>
    /// Time bucket size for time-series data in minutes (default: 30 minutes)
    /// </summary>
    public int TimeBucketMinutes { get; set; } = 30;

    /// <summary>
    /// Filter by specific consensus algorithms (optional)
    /// </summary>
    public List<string>? AlgorithmFilter { get; set; }

    /// <summary>
    /// Minimum simulation duration to include (in seconds)
    /// </summary>
    public int? MinSimulationDuration { get; set; }

    /// <summary>
    /// Maximum number of results to return for time-series data
    /// </summary>
    public int MaxDataPoints { get; set; } = 1000;
}

/// <summary>
/// Comprehensive analytics summary containing all key metrics and statistics
/// </summary>
public class AnalyticsSummary
{
    /// <summary>
    /// Total number of simulations analyzed
    /// </summary>
    public int TotalSimulations { get; set; }

    /// <summary>
    /// Total consensus rounds across all included simulations. Distinct from
    /// TotalBlocks because a failed round counts toward TotalRounds but
    /// produces no block.
    /// </summary>
    public long TotalRounds { get; set; }

    /// <summary>
    /// Total number of blocks created across all simulations
    /// </summary>
    public long TotalBlocks { get; set; }

    /// <summary>
    /// Total number of transactions processed
    /// </summary>
    public long TotalTransactions { get; set; }

    /// <summary>
    /// Total number of nodes across all simulations
    /// </summary>
    public int TotalNodes { get; set; }

    /// <summary>
    /// Average blocks per simulation
    /// </summary>
    public double AverageBlocksPerSimulation { get; set; }

    /// <summary>
    /// Average transactions per block
    /// </summary>
    public double AverageTransactionsPerBlock { get; set; }

    /// <summary>
    /// Average simulation duration in seconds
    /// </summary>
    public double AverageSimulationDuration { get; set; }

    /// <summary>
    /// Statistics for each node showing winner distribution
    /// </summary>
    public Dictionary<string, NodeWinnerStats> NodeStats { get; set; } = new();

    /// <summary>
    /// Performance metrics by consensus algorithm
    /// </summary>
    public Dictionary<string, AlgorithmPerformanceMetrics> AlgorithmPerformance { get; set; } = new();

    /// <summary>
    /// Time-series data for visualization (when requested)
    /// </summary>
    public List<TimeSeriesDataPoint> TimeSeriesData { get; set; } = new();

    /// <summary>
    /// Date range of the analyzed data
    /// </summary>
    public DateTime StartDate { get; set; }

    /// <summary>
    /// End date of the analyzed data
    /// </summary>
    public DateTime EndDate { get; set; }

    /// <summary>
    /// Timestamp when this summary was generated
    /// </summary>
    public DateTime GeneratedAt { get; set; } = DateTime.UtcNow;

    public string DataBasis { get; set; } = "Stored canonical block counts; run completion is a lifecycle status, not consensus success. Block rate uses matched completed-run wall-clock duration and depends on playback. Transaction throughput uses persisted theatre virtual time. Timeline buckets group entire recorded run outcomes by run start, not events occurring within the bucket. Physical node uptime, efficiency and stability scores are unmeasured (null). Different configurations are not controlled comparisons.";

    /// <summary>
    /// Most active consensus algorithm by simulation count
    /// </summary>
    public string? MostUsedAlgorithm { get; set; }

    /// <summary>
    /// Algorithm with highest completed-run fraction; not a consensus performance ranking
    /// </summary>
    public string? BestPerformingAlgorithm { get; set; }

    /// <summary>
    /// Node with highest block production rate
    /// </summary>
    public string? TopPerformingNode { get; set; }

    /// <summary>
    /// Distribution of simulation statuses
    /// </summary>
    public Dictionary<string, int> StatusDistribution { get; set; } = new();
}

/// <summary>
/// Statistics for individual node performance and block production
/// </summary>
public class NodeWinnerStats
{
    /// <summary>
    /// Node identifier/name
    /// </summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>
    /// Total number of blocks produced by this node
    /// </summary>
    public int BlocksProduced { get; set; }

    /// <summary>
    /// Percentage of total blocks produced by this node
    /// </summary>
    public double WinRate { get; set; }

    /// <summary>
    /// Average time between block productions (in seconds)
    /// </summary>
    public double? AverageBlockTime { get; set; }

    /// <summary>
    /// Fastest block production time (in seconds)
    /// </summary>
    public double? FastestBlockTime { get; set; }

    /// <summary>
    /// Slowest block production time (in seconds)
    /// </summary>
    public double? SlowestBlockTime { get; set; }

    /// <summary>
    /// Number of simulations this node participated in
    /// </summary>
    public int SimulationsParticipated { get; set; }

    /// <summary>
    /// Average blocks per simulation for this node
    /// </summary>
    public double AverageBlocksPerSimulation { get; set; }

    /// <summary>
    /// Physical uptime in seconds; null because availability history is not recorded
    /// </summary>
    public double? TotalUptime { get; set; }

    /// <summary>
    /// Performance ranking compared to other nodes (1 = best)
    /// </summary>
    public int PerformanceRank { get; set; }

    /// <summary>
    /// Legacy node efficiency score; null because physical uptime is not recorded
    /// </summary>
    public double? EfficiencyScore { get; set; }
}

/// <summary>
/// Performance metrics and statistics for consensus algorithms
/// </summary>
public class AlgorithmPerformanceMetrics
{
    /// <summary>
    /// Algorithm name/type
    /// </summary>
    public string AlgorithmName { get; set; } = string.Empty;

    /// <summary>
    /// Total number of simulations using this algorithm
    /// </summary>
    public int TotalSimulations { get; set; }

    /// <summary>
    /// Average blocks produced per simulation
    /// </summary>
    public double AverageBlocksPerSimulation { get; set; }

    /// <summary>
    /// Average simulation duration in seconds
    /// </summary>
    public double AverageSimulationDuration { get; set; }

    /// <summary>
    /// Average block generation rate (blocks per second)
    /// </summary>
    public double AverageBlockRate { get; set; }

    /// <summary>
    /// Transactions divided by summed virtual seconds across qualifying persisted theatre runs; null without observations
    /// </summary>
    public double? AverageTransactionThroughput { get; set; }

    /// <summary>Persisted theatre snapshots with transactions and a positive virtual duration.</summary>
    public int ThroughputSampleCount { get; set; }

    /// <summary>
    /// Success rate (percentage of completed simulations)
    /// </summary>
    public double SuccessRate { get; set; }

    /// <summary>
    /// Total computing time spent on this algorithm (in seconds)
    /// </summary>
    public double TotalComputingTime { get; set; }

    /// <summary>
    /// Average number of nodes per simulation
    /// </summary>
    public double AverageNodesPerSimulation { get; set; }

    /// <summary>
    /// Legacy network efficiency score; null because no validated measurement is recorded
    /// </summary>
    public double? NetworkEfficiency { get; set; }

    /// <summary>
    /// Legacy stability score; null because no validated measurement is recorded
    /// </summary>
    public double? StabilityScore { get; set; }

    /// <summary>
    /// Best performing simulation ID for this algorithm
    /// </summary>
    public Guid? BestSimulationId { get; set; }

    /// <summary>
    /// Worst performing simulation ID for this algorithm
    /// </summary>
    public Guid? WorstSimulationId { get; set; }

    /// <summary>
    /// Gini coefficient of leader/proposer distribution (0 = perfect equality, 1 = one node leads all).
    /// </summary>
    public double LeaderGini { get; set; }

    /// <summary>
    /// Shannon entropy (bits) of leader/proposer distribution. Higher = more decentralized.
    /// </summary>
    public double LeaderEntropy { get; set; }

    /// <summary>
    /// 95th-percentile inter-block time in milliseconds across all blocks for this algorithm.
    /// </summary>
    public double P95BlockTimeMs { get; set; }

    /// <summary>
    /// 99th-percentile inter-block time in milliseconds.
    /// </summary>
    public double P99BlockTimeMs { get; set; }
}

/// <summary>
/// Time-series data point for analytics charts and visualizations
/// </summary>
public class TimeSeriesDataPoint
{
    /// <summary>
    /// Timestamp for this data point
    /// </summary>
    public DateTime Timestamp { get; set; }

    /// <summary>
    /// Currently running simulations in this run-start cohort; not historical concurrency
    /// </summary>
    public int ActiveSimulations { get; set; }

    /// <summary>
    /// Stored canonical blocks belonging to runs started in this time bucket
    /// </summary>
    public int BlocksCreated { get; set; }

    /// <summary>
    /// Canonical block transaction counts belonging to runs started in this time bucket
    /// </summary>
    public int TransactionsProcessed { get; set; }

    /// <summary>
    /// Average block generation rate for this time period
    /// </summary>
    public double AverageBlockRate { get; set; }

    /// <summary>
    /// Configured stored nodes in this run-start cohort; not historical availability
    /// </summary>
    public int ActiveNodes { get; set; }

    /// <summary>
    /// Distribution of algorithms active in this time period
    /// </summary>
    public Dictionary<string, int> AlgorithmDistribution { get; set; } = new();

    /// <summary>
    /// System performance metrics for this time period
    /// </summary>
    public Dictionary<string, double> PerformanceMetrics { get; set; } = new();

    /// <summary>
    /// Custom metrics that can be added dynamically
    /// </summary>
    public Dictionary<string, object> CustomMetrics { get; set; } = new();
}