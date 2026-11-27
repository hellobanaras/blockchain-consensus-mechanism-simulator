using Consensus.Core.Simulation.Teaching;
using System.Text.Json;

namespace Consensus.Core.Tests;

public class StudyGuideTests
{
    [Fact]
    public void CurriculumCoversEveryProtocolAndEveryQuestionExplainsEveryOption()
    {
        Assert.Equal(8, StudyGuide.Modules.Count);
        Assert.Equal(40, StudyGuide.Questions.Count);
        Assert.Equal(StudyGuide.Modules.Count, StudyGuide.Modules.Select(m => m.Id).Distinct().Count());
        Assert.Equal(StudyGuide.Questions.Count, StudyGuide.Questions.Select(q => q.Id).Distinct().Count());
        foreach (var module in StudyGuide.Modules)
        {
            Assert.Equal(5, StudyGuide.Questions.Count(q => q.ModuleId == module.Id));
            Assert.Equal(4, module.Steps.Count);
            Assert.NotEmpty(module.PredictionAnswer);
            Assert.NotEmpty(module.Misconception);
            Assert.NotEmpty(module.Limits);
            Assert.NotEmpty(module.Sources);
            Assert.All(module.Sources, source => Assert.Equal("https", new Uri(source.Url).Scheme));
            if (module.ScenarioKey != null) Assert.True(TeachingScenarios.All.ContainsKey(module.ScenarioKey));
        }
        Assert.Equal(TeachingScenarios.All.Keys.Order(), StudyGuide.Modules.Where(m => m.ScenarioKey != null).Select(m => m.ScenarioKey!).Order());
        foreach (var question in StudyGuide.Questions)
        {
            Assert.NotNull(StudyGuide.GetModule(question.ModuleId));
            Assert.Equal(4, question.Options.Count);
            Assert.Equal(question.Options.Count, question.Explanations.Count);
            Assert.Equal(4, question.Options.Distinct().Count());
            Assert.InRange(question.CorrectIndex, 0, 3);
            Assert.All(question.Explanations, explanation => Assert.True(explanation.Length >= 15, question.Id));
            Assert.StartsWith("Correct.", question.Explanations[question.CorrectIndex]);
        }
    }

    [Fact]
    public void RetryChangesLatestScoreButPreservesFirstSubmittedAnswer()
    {
        var progress = new StudyProgress();
        var question = StudyGuide.Questions[0];
        var wrong = (question.CorrectIndex + 1) % 4;
        progress.Record(question, wrong);
        Assert.Equal(0, progress.FirstCorrect);
        Assert.True(progress.NeedsReview(question));
        progress.Record(question, question.CorrectIndex);
        Assert.Equal(wrong, progress.FirstAnswers[question.Id]);
        Assert.Equal(0, progress.FirstCorrect);
        Assert.Equal(1, progress.LatestCorrect);
        Assert.False(progress.NeedsReview(question));
        Assert.Single(progress.FirstAnswers);
    }

    [Fact]
    public void InvalidSelectionsCannotAlterScore()
    {
        var progress = new StudyProgress();
        var question = StudyGuide.Questions[0];
        Assert.Throws<ArgumentOutOfRangeException>(() => progress.Record(question, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => progress.Record(question, 4));
        Assert.Empty(progress.FirstAnswers);
        Assert.Empty(progress.LatestAnswers);
    }

    [Fact]
    public void PersistedProgressSurvivesRoundTripAndRejectsUnknownOrBrokenAnswers()
    {
        var question = StudyGuide.Questions[0];
        var second = StudyGuide.Questions[1];
        var progress = new StudyProgress
        {
            FirstAnswers = new() { [question.Id] = question.CorrectIndex, [second.Id] = 99, ["unknown-question"] = 1 },
            LatestAnswers = new() { [question.Id] = -1, [second.Id] = second.CorrectIndex, ["unknown-question"] = 1 },
            ReviewedModules = ["pow", "unknown-module"]
        };
        var restored = JsonSerializer.Deserialize<StudyProgress>(JsonSerializer.Serialize(progress))!.Sanitize();
        Assert.Single(restored.FirstAnswers);
        Assert.Single(restored.LatestAnswers);
        Assert.Equal(question.CorrectIndex, restored.LatestAnswers[question.Id]);
        Assert.Equal(1, restored.FirstCorrect);
        Assert.Equal(1, restored.LatestCorrect);
        Assert.Equal(["pow"], restored.ReviewedModules);
    }

    [Fact]
    public void AChangedCurriculumVersionCannotSilentlyReuseAnOldAnswerKey()
    {
        var progress = new StudyProgress { Version = "old-curriculum", ReviewedModules = ["pow"] };
        progress.Record(StudyGuide.Questions[0], 0);
        var restored = progress.Sanitize();
        Assert.Equal(StudyGuide.Version, restored.Version);
        Assert.Empty(restored.FirstAnswers);
        Assert.Empty(restored.ReviewedModules);
    }

    [Fact]
    public void NullCollectionsFromDamagedBrowserStorageBecomeAnEmptySession()
    {
        var restored = JsonSerializer.Deserialize<StudyProgress>("{\"Version\":\"" + StudyGuide.Version + "\",\"FirstAnswers\":null,\"LatestAnswers\":null,\"ReviewedModules\":null}")!.Sanitize();
        Assert.Empty(restored.FirstAnswers);
        Assert.Empty(restored.LatestAnswers);
        Assert.Empty(restored.ReviewedModules);
    }
}
