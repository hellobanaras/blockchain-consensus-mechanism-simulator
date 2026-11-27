using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Authorization;
using System.Collections.Concurrent;

namespace Consensus.Web.Hubs;

/// <summary>
/// Legacy analytics contract. This hub is not mapped by the application; recorded
/// analytics are served by the repository-backed dashboards. Never generate telemetry.
/// </summary>
[Authorize(Roles = "Admin,Operator,Viewer")]
public class AnalyticsHub : Hub
{
    private readonly ILogger<AnalyticsHub> _logger;
    
    // Track connected clients and their subscriptions
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _userSubscriptions = new();
    private static readonly ConcurrentDictionary<string, DateTime> _lastActivity = new();

    public AnalyticsHub(ILogger<AnalyticsHub> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Handle client connection
    /// </summary>
    public override async Task OnConnectedAsync()
    {
        var connectionId = Context.ConnectionId;
        var userId = Context.UserIdentifier ?? "anonymous";
        
        _logger.LogInformation("Analytics client connected: {ConnectionId} for user {UserId}", connectionId, userId);
        
        // Initialize user subscriptions if not exists
        _userSubscriptions.TryAdd(connectionId, new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase));
        _lastActivity[connectionId] = DateTime.UtcNow;
        
        // Send initial analytics data
        await SendInitialAnalyticsData();
        
        // Add to default analytics group
        await Groups.AddToGroupAsync(connectionId, "AnalyticsClients");
        
        await base.OnConnectedAsync();
    }

    /// <summary>
    /// Handle client disconnection
    /// </summary>
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var connectionId = Context.ConnectionId;
        
        _logger.LogInformation("Analytics client disconnected: {ConnectionId}", connectionId);
        
        // Clean up user subscriptions
        _userSubscriptions.TryRemove(connectionId, out _);
        _lastActivity.TryRemove(connectionId, out _);
        
        // Remove from all groups
        await Groups.RemoveFromGroupAsync(connectionId, "AnalyticsClients");
        
        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Subscribe to specific analytics updates
    /// </summary>
    /// <param name="subscriptionType">Type of analytics to subscribe to</param>
    public async Task SubscribeToAnalytics(string subscriptionType)
    {
        var connectionId = Context.ConnectionId;
        
        if (_userSubscriptions.TryGetValue(connectionId, out var subscriptions))
        {
            subscriptions.TryAdd(subscriptionType, 0);
            _lastActivity[connectionId] = DateTime.UtcNow;
            
            _logger.LogDebug("Client {ConnectionId} subscribed to {SubscriptionType}", connectionId, subscriptionType);
            
            // Add to specific group based on subscription type
            var groupName = $"Analytics_{subscriptionType}";
            await Groups.AddToGroupAsync(connectionId, groupName);
            
            // Send current data for this subscription type
            await SendSubscriptionData(subscriptionType);
        }
    }

    /// <summary>
    /// Unsubscribe from specific analytics updates
    /// </summary>
    /// <param name="subscriptionType">Type of analytics to unsubscribe from</param>
    public async Task UnsubscribeFromAnalytics(string subscriptionType)
    {
        var connectionId = Context.ConnectionId;
        
        if (_userSubscriptions.TryGetValue(connectionId, out var subscriptions))
        {
            subscriptions.TryRemove(subscriptionType, out _);
            _lastActivity[connectionId] = DateTime.UtcNow;
            
            _logger.LogDebug("Client {ConnectionId} unsubscribed from {SubscriptionType}", connectionId, subscriptionType);
            
            // Remove from specific group
            var groupName = $"Analytics_{subscriptionType}";
            await Groups.RemoveFromGroupAsync(connectionId, groupName);
        }
    }

    /// <summary>
    /// Request real-time statistics update
    /// </summary>
    public async Task RequestRealTimeStats()
    {
        var connectionId = Context.ConnectionId;
        _lastActivity[connectionId] = DateTime.UtcNow;
        
        try
        {
            var stats = Unavailable("realtime");
            
            // Send to requesting client
            await Clients.Caller.SendAsync("RealTimeStatsUpdate", stats);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending real-time stats to client {ConnectionId}", connectionId);
            await Clients.Caller.SendAsync("Error", "Failed to retrieve real-time statistics");
        }
    }

    /// <summary>
    /// Request chart data update
    /// </summary>
    /// <param name="chartType">Type of chart to update</param>
    /// <param name="timeRange">Time range for chart data</param>
    public async Task RequestChartUpdate(string chartType, string timeRange = "Last 24 Hours")
    {
        var connectionId = Context.ConnectionId;
        _lastActivity[connectionId] = DateTime.UtcNow;
        
        try
        {
            var chartData = Unavailable($"chart:{chartType}");
            
            // Send to requesting client
            await Clients.Caller.SendAsync("ChartDataUpdate", new { chartType, data = chartData, timeRange });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending chart update to client {ConnectionId} for chart {ChartType}", connectionId, chartType);
            await Clients.Caller.SendAsync("Error", $"Failed to update chart: {chartType}");
        }
    }

    /// <summary>
    /// Get active client statistics
    /// </summary>
    public async Task GetClientStats()
    {
        var connectionId = Context.ConnectionId;
        _lastActivity[connectionId] = DateTime.UtcNow;
        
        var stats = new
        {
            TotalConnectedClients = _userSubscriptions.Count,
            ActiveSubscriptions = _userSubscriptions.Values.SelectMany(s => s.Keys).GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count()),
            ServerTime = DateTime.UtcNow,
            ConnectionId = connectionId
        };
        
        await Clients.Caller.SendAsync("ClientStatsUpdate", stats);
    }

    #region Private Helper Methods

    private async Task SendInitialAnalyticsData()
    {
        try
        {
            var initialStats = Unavailable("realtime");
            await Clients.Caller.SendAsync("InitialAnalyticsData", initialStats);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending initial analytics data");
        }
    }

    private async Task SendSubscriptionData(string subscriptionType)
    {
        try
        {
            await Clients.Caller.SendAsync($"{subscriptionType}Data", Unavailable(subscriptionType));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error sending subscription data for {SubscriptionType}", subscriptionType);
        }
    }

    // Data is deliberately null: absent instrumentation is not a measurement of zero.
    // Keep request/event names for a clear response if a legacy consumer is re-enabled.
    private static object Unavailable(string requestedData) => new
    {
        Available = false,
        Status = "unavailable",
        Source = "not-instrumented",
        Data = (object?)null,
        RequestedData = requestedData,
        Reason = "This legacy analytics stream has no recorded data source. Open recorded analytics or a live simulation to inspect measured results.",
        RecordedAnalyticsUrl = "/specialized-analytics",
        BenchmarkEvidenceUrl = "/performance-baselines",
        OverviewUrl = "/analytics-v3",
        Timestamp = DateTime.UtcNow
    };

    #endregion

    #region Static Utility Methods

    /// <summary>
    /// Get the number of currently connected analytics clients
    /// </summary>
    public static int GetConnectedClientsCount()
    {
        return _userSubscriptions.Count;
    }

    /// <summary>
    /// Get subscription statistics
    /// </summary>
    public static Dictionary<string, int> GetSubscriptionStats()
    {
        return _userSubscriptions.Values
            .SelectMany(s => s.Keys)
            .GroupBy(s => s)
            .ToDictionary(g => g.Key, g => g.Count());
    }

    /// <summary>
    /// Clean up inactive connections
    /// </summary>
    public static void CleanupInactiveConnections(TimeSpan maxInactivity)
    {
        var cutoff = DateTime.UtcNow - maxInactivity;
        var inactiveConnections = _lastActivity
            .Where(kvp => kvp.Value < cutoff)
            .Select(kvp => kvp.Key)
            .ToList();

        foreach (var connectionId in inactiveConnections)
        {
            _userSubscriptions.TryRemove(connectionId, out _);
            _lastActivity.TryRemove(connectionId, out _);
        }
    }

    #endregion
}
