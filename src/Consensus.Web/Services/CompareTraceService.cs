using System.Collections.Concurrent;
using Consensus.Core.Enums;
using Consensus.Core.Simulation;
using Consensus.Core.Simulation.Teaching;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Web.Services;

/// <summary>
/// Plays Compare runs in batch mode and keeps the most recent ones in memory. Setups come from
/// the URL, so the cache is bounded. A run depends only on its protocol and the shared world,
/// so the same run serves every protocol set it appears in.
/// </summary>
public sealed class CompareTraceService
{
    private const int Capacity = 32;
    private readonly ConcurrentDictionary<string, Lazy<ComparisonRun>> cache = new();
    private readonly ConcurrentQueue<string> order = new();

    public ComparisonRun Run(ComparisonSetup setup, ConsensusAlgorithm algorithm)
    {
        var id = (setup with { Protocols = [algorithm] }).Key;
        var run = cache.GetOrAdd(id, _ =>
        {
            order.Enqueue(id);
            return new Lazy<ComparisonRun>(() => ComparisonSetup.Play(setup, algorithm));
        });
        while (cache.Count > Capacity && order.TryDequeue(out var oldest)) cache.TryRemove(oldest, out _);
        return run.Value;
    }

    /// <summary>The same paged shape as the Learn traces, so the theatre loads either.</summary>
    public string? PageJson(string key, string protocol, long from, int count)
    {
        if (!ComparisonSetup.TryParse(key, out var setup)
            || !SimulationFactory.TryParseAlgorithm(protocol, out var algorithm)
            || !setup.Protocols.Contains(algorithm))
            return null;
        var run = Run(setup, algorithm);
        var rounds = run.Rounds.Where(r => r.Round >= from).Take(Math.Clamp(count, 1, 500));
        return TraceJson.Serialize(new { header = run.Header, rounds });
    }
}
