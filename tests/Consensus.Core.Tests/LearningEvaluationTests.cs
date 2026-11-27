using System.Globalization;
using System.Text.Json;
using Consensus.Core.Simulation.Teaching;

namespace Consensus.Core.Tests;

public class LearningEvaluationTests
{
    [Fact]
    public void IncompleteAndInvalidResponsesCannotBeScoredOrExported()
    {
        var a = new EvaluationAttempt();
        Assert.Null(LearningEvaluation.Score(LearningEvaluation.Pre, a.PreAnswers));
        Assert.Null(LearningEvaluation.UsabilityScore(a.SusAnswers));
        Assert.Null(LearningEvaluation.UsabilityScore([1, 2]));
        Assert.False(a.Complete);
        Assert.Throws<InvalidOperationException>(() => LearningEvaluation.Csv(a));
        a.Stage = 1;
        Assert.False(a.IsValid());
    }

    [Fact]
    public void ReverseScoringHasKnownEndpointsAndNeutralScore()
    {
        Assert.Equal(100, LearningEvaluation.UsabilityScore([5, 1, 5, 1, 5, 1, 5, 1, 5, 1]));
        Assert.Equal(0, LearningEvaluation.UsabilityScore([1, 5, 1, 5, 1, 5, 1, 5, 1, 5]));
        Assert.Equal(50, LearningEvaluation.UsabilityScore([3, 3, 3, 3, 3, 3, 3, 3, 3, 3]));
        Assert.Null(LearningEvaluation.UsabilityScore([6, 1, 5, 1, 5, 1, 5, 1, 5, 1]));
    }

    [Fact]
    public void SavedPracticeStateAndCompletedExportPreserveItemResponses()
    {
        var a = new EvaluationAttempt { Stage = 1, PreAnswers = LearningEvaluation.Pre.Select(q => q.Correct).ToArray() };
        var restored = JsonSerializer.Deserialize<EvaluationAttempt>(JsonSerializer.Serialize(a))!;
        Assert.True(restored.IsValid());
        Assert.Equal(a.PreAnswers, restored.PreAnswers);
        restored.Stage = 3;
        restored.PostAnswers = LearningEvaluation.Post.Select(q => q.Correct).ToArray();
        restored.SusAnswers = [5, 1, 5, 1, 4, 2, 5, 1, 5, 1];
        Assert.True(restored.Complete);
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            var commaCulture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            commaCulture.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = commaCulture;
            var csv = LearningEvaluation.Csv(restored);
            Assert.Contains(",95,", csv);
            Assert.Equal(11, csv.Split('\n')[1].Split(',').Length);
            Assert.Contains(string.Join(';', restored.SusAnswers), csv);
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    [Fact]
    public void PreAndPostCoverSameConceptsWithDifferentPromptsAndExplanations()
    {
        Assert.Equal(LearningEvaluation.Pre.Select(q => q.Id), LearningEvaluation.Post.Select(q => q.Id));
        foreach (var (pre, post) in LearningEvaluation.Pre.Zip(LearningEvaluation.Post))
        {
            Assert.NotEqual(pre.Question, post.Question);
            Assert.NotEmpty(pre.Explanation);
            Assert.NotEmpty(post.Explanation);
        }
    }
}
