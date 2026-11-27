using System.Collections.Concurrent;
using Consensus.Core.Simulation;
using Consensus.Core.Simulation.Teaching;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Web.Services;

/// <summary>
/// Serves the <see cref="TeachingScenarios"/> traces to the Learn pages. Each is played once
/// in batch mode on first request and kept in memory, so the pages need no database and
/// every learner sees the same moments.
/// </summary>
public sealed class ScriptedTraceService
{
    private readonly ConcurrentDictionary<string, Lazy<(TraceHeader Header, List<RoundTrace> Rounds)>> cache = new();

    /// <summary>The same paged shape as the recorded-trace endpoint, so the theatre loads either.</summary>
    public string? PageJson(string key, long from, int count)
    {
        if (!TeachingScenarios.All.TryGetValue(key, out var scenario)) return null;
        var (header, all) = cache.GetOrAdd(key, _ => new(() =>
        {
            var (engine, played) = SimulationFactory.Play(scenario.Request, scenario.Request.RandomSeed ?? 42);
            return (engine.Header, played);
        })).Value;
        var rounds = all.Where(r => r.Round >= from).Take(Math.Clamp(count, 1, 500));
        return TraceJson.Serialize(new { header, rounds });
    }
}
