using Consensus.Core.Simulation;
using Consensus.Core.Simulation.Teaching;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Tests;

public class TeachingScenarioTests
{
    public static TheoryData<string> Keys => new(TeachingScenarios.All.Keys);

    [Theory]
    [MemberData(nameof(Keys))]
    public void EveryChapterLandsOnARealEventInOrder(string key)
    {
        var scenario = TeachingScenarios.All[key];
        Assert.Empty(scenario.Request.Validate());
        var (_, rounds) = SimulationFactory.Play(scenario.Request, scenario.Request.RandomSeed!.Value);
        var events = rounds.SelectMany(r => r.Events).ToList();

        var previous = double.NegativeInfinity;
        foreach (var chapter in scenario.Chapters)
        {
            var hits = events.Where(e => Matches(e, chapter)).ToList();
            Assert.True(hits.Count > chapter.Nth, $"'{chapter.Label}': only {hits.Count} {chapter.Kind} events");
            var t = hits[chapter.Nth].T;
            Assert.True(t >= previous, $"'{chapter.Label}' at {t:F0} ms comes before the chapter ahead of it ({previous:F0} ms)");
            previous = t;
        }
    }

    private static bool Matches(TraceEvent e, Chapter chapter) =>
        e.Kind.ToString() == chapter.Kind
        && (chapter.Phase == null || e.Phase == chapter.Phase)
        && (chapter.Data ?? new Dictionary<string, object>()).All(want =>
            e.Data != null && e.Data.TryGetValue(want.Key, out var value) && Equals(value, want.Value));
}
