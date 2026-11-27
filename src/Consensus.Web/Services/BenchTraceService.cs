using System.Collections.Concurrent;
using Consensus.Core.Simulation.Teaching;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Web.Services;

/// <summary>
/// Plays Playground runs in batch mode and keeps the most recent ones in memory. Setups come
/// from the URL, so the cache is bounded; the page and its theatre share one run per key.
/// </summary>
public sealed class BenchTraceService
{
    private const int Capacity = 24;
    private readonly ConcurrentDictionary<string, Lazy<BenchRun>> cache = new();
    private readonly ConcurrentQueue<string> order = new();

    public BenchRun Run(BenchSetup setup)
    {
        var key = setup.Key;
        var run = cache.GetOrAdd(key, _ =>
        {
            order.Enqueue(key);
            return new Lazy<BenchRun>(setup.Play);
        });
        while (cache.Count > Capacity && order.TryDequeue(out var oldest)) cache.TryRemove(oldest, out _);
        return run.Value;
    }

    /// <summary>The same paged shape as the Learn traces, so the theatre loads either.</summary>
    public string? PageJson(string key, long from, int count)
    {
        if (!BenchSetup.TryParse(key, out var setup) || setup.Validate().Count > 0) return null;
        var run = Run(setup);
        var rounds = run.Rounds.Where(r => r.Round >= from).Take(Math.Clamp(count, 1, 500));
        return TraceJson.Serialize(new { header = run.Header, rounds });
    }
}
