using System.Text.Json;
using Consensus.Core.Simulation;
using Consensus.Core.Simulation.Teaching;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Tests;

/// <summary>
/// Plays every lab in wwwroot/labs through the engine the way a learner would: each act
/// lands at the next round start, and each waiting step only counts events after the
/// moment the previous one paused on (or at it, from rounds planned since), the rule the
/// theatre's watch() applies live. Hesitation lets extra rounds play before acting.
/// </summary>
public class LabRehearsalTests
{
    private static readonly string LabsDir = FindLabs();

    public static TheoryData<string, int> Cases()
    {
        var data = new TheoryData<string, int>();
        foreach (var file in Directory.GetFiles(LabsDir, "*.json").Order())
            foreach (var hesitation in new[] { 0, 1, 2, 5 })
                data.Add(Path.GetFileName(file), hesitation);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void LabCompletesOnItsSeed(string file, int hesitation)
    {
        var lab = LabDefinition.Parse(File.ReadAllText(Path.Combine(LabsDir, file)));
        Assert.Empty(lab.Validate());
        Assert.Equal(Path.GetFileNameWithoutExtension(file), lab.Id);

        var engine = SimulationFactory.CreateEngine(lab.Run.ToRequest(lab.Title), lab.Run.Seed);
        var rounds = new List<RoundTrace>();
        var playhead = double.NegativeInfinity;
        var known = 0;

        foreach (var step in lab.Steps)
        {
            if (step.Type == "act")
            {
                for (var i = 0; i < hesitation && !engine.Finished; i++)
                {
                    rounds.Add(engine.PlanNextRound());
                    playhead = rounds[^1].EndT;
                    known = rounds.Count;
                }
                if (step.Fault != null) engine.EnqueueFault(step.Fault);
                if (step.Policy != null) Assert.True(engine.EnqueuePolicy(step.Policy.Key, step.Policy.Value), $"unknown policy {step.Policy.Key}");
            }
            if (step.WaitFor is not { } spec) continue;
            var hit = Next(spec);
            Assert.True(hit != null, $"step '{step.Id}' never saw {spec.Kind} within {rounds.Count} rounds");
            var (e, round) = hit!.Value;
            if (step.Type != "act" && step.Explain != null)
            {
                var missing = LabText.Unresolved(step.Explain, round.Round, e.Node, round.Outcome.Reason,
                    e.Data == null ? null : JsonSerializer.SerializeToElement(e.Data)).ToList();
                Assert.True(missing.Count == 0, $"step '{step.Id}' explain has no value for {string.Join(", ", missing)} on {e.Kind}");
            }
            playhead = e.T;
            known = rounds.Count;
        }

        (TraceEvent, RoundTrace)? Next(TraceSpec spec)
        {
            for (var i = 0; ; i++)
            {
                if (i == rounds.Count)
                {
                    if (engine.Finished) return null;
                    rounds.Add(engine.PlanNextRound());
                }
                var round = rounds[i];
                if (round.EndT < playhead) continue;
                foreach (var e in round.Events)
                {
                    var after = e.T > playhead || (e.T == playhead && i >= known);
                    if (after && spec.Matches(e, round)) return (e, round);
                }
            }
        }
    }

    private static string FindLabs()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var labs = Path.Combine(dir.FullName, "src", "Consensus.Web", "wwwroot", "labs");
            if (Directory.Exists(labs)) return labs;
        }
        throw new DirectoryNotFoundException("src/Consensus.Web/wwwroot/labs was not found above the test output");
    }
}
