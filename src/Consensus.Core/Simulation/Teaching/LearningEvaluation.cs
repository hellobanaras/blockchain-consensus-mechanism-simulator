using System.Globalization;

namespace Consensus.Core.Simulation.Teaching;

/// <summary>Local, anonymous formative assessment. No claims of validated learning gain.</summary>
public static class LearningEvaluation
{
    public const string Version = "academy-evaluation-v2";
    public record Item(string Id, string Question, int Correct, string Explanation);
    public static readonly Item[] Pre =
    [
        new("hash", "A block records the previous block's digest to link the chain.", 1, "The previous-hash field links the blocks. Hashing reveals inconsistent edits; consensus decides which history is accepted."),
        new("pow", "A newly mined PoW block has immediate, irreversible finality.", 0, "Competing valid branches can exist. Confirmations reduce reorganization risk under assumptions; they do not give an unconditional guarantee."),
        new("pbft", "Classic PBFT with 7 replicas can tolerate up to 2 Byzantine replicas under its assumptions.", 1, "n ≥ 3f + 1, so f = 2. A commit quorum has 2f + 1 = 5 distinct voters; not every voter must be honest."),
        new("pos", "Stake-weighted proposer selection means the wealthiest validator must win every slot.", 0, "Stake changes probability, not certainty. Selection and finality rules depend on the particular PoS design."),
        new("dpos", "Voting for delegates and producing a block are separate steps in DPoS.", 1, "An election chooses a committee; its members then follow the production schedule. Stakeholders can change their votes."),
        new("poet", "A PoET timer simulation proves the computer is using genuine trusted hardware.", 0, "A simulated timer is a model. Real trust requires attestation and the security assumptions of the hardware and protocol.")
    ];
    public static readonly Item[] Post =
    [
        new("hash", "Recomputing an edited block's hash automatically makes every other node accept the edit.", 0, "Other nodes still verify links and protocol rules. A locally consistent chain is not automatically the accepted distributed history."),
        new("pow", "An honest network can temporarily have two valid PoW branches because messages arrive at different times.", 1, "Concurrent discovery and propagation delay can produce an honest fork. Fork choice eventually selects a branch under the model's assumptions."),
        new("pbft", "In classic PBFT, a quorum of 5 among 7 replicas is required to contain 5 honest replicas.", 0, "With at most 2 faulty replicas, a quorum of 5 contains at least 3 honest replicas. Quorum intersection protects safety; it is not an honesty certificate for every voter."),
        new("pos", "A validator with 25% of eligible stake has 25% selection probability in a simple stake-weighted lottery.", 1, "The weight is stake divided by total eligible stake. A finite sequence need not produce exactly that percentage of wins."),
        new("dpos", "Delegating votes removes all risks of committee collusion or concentration.", 0, "A small committee can coordinate efficiently but can also concentrate control. Governance and vote concentration must be examined."),
        new("poet", "Unexpectedly frequent wins can be a warning signal in a PoET teaching model, but are not by themselves proof of cheating.", 1, "Statistical tests depend on sample size and false-positive thresholds. Hardware attestation is a separate question.")
    ];

    public static int? Score(IReadOnlyList<Item> items, IReadOnlyList<int>? answers) =>
        answers is null || answers.Count != items.Count || answers.Any(x => x is < 0 or > 1)
            ? null : items.Where((q, i) => q.Correct == answers[i]).Count();

    // Brooke (1996): positive items response-1; negative items 5-response, sum ×2.5.
    // The application uses adapted wording, so it explicitly reports a SUS-style score.
    public static double? UsabilityScore(IReadOnlyList<int>? answers) =>
        answers is null || answers.Count != 10 || answers.Any(x => x is < 1 or > 5)
            ? null : answers.Select((x, i) => i % 2 == 0 ? x - 1 : 5 - x).Sum() * 2.5;

    public static string Csv(EvaluationAttempt attempt)
    {
        if (!attempt.Complete) throw new InvalidOperationException("Complete all assessment and usability items before export.");
        var pre = Score(Pre, attempt.PreAnswers)!.Value;
        var post = Score(Post, attempt.PostAnswers)!.Value;
        var header = "version,attemptId,timestamp,preScore,postScore,itemCount,scoreChange,susStyleScore,preAnswers,postAnswers,susAnswers";
        var row = string.Join(",", Version, attempt.Id.ToString("D"), attempt.SavedAt.ToString("O", CultureInfo.InvariantCulture),
            pre, post, Pre.Length, post - pre, UsabilityScore(attempt.SusAnswers)!.Value.ToString("0.##", CultureInfo.InvariantCulture),
            string.Join(';', attempt.PreAnswers), string.Join(';', attempt.PostAnswers), string.Join(';', attempt.SusAnswers));
        return header + "\n" + row + "\n";
    }
}

public sealed class EvaluationAttempt
{
    public string Version { get; set; } = LearningEvaluation.Version;
    public Guid Id { get; set; } = Guid.NewGuid();
    public int Stage { get; set; }
    public int[] PreAnswers { get; set; } = Enumerable.Repeat(-1, LearningEvaluation.Pre.Length).ToArray();
    public int[] PostAnswers { get; set; } = Enumerable.Repeat(-1, LearningEvaluation.Post.Length).ToArray();
    public int[] SusAnswers { get; set; } = new int[10];
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.UtcNow;
    public bool Complete => LearningEvaluation.Score(LearningEvaluation.Pre, PreAnswers).HasValue
        && LearningEvaluation.Score(LearningEvaluation.Post, PostAnswers).HasValue
        && LearningEvaluation.UsabilityScore(SusAnswers).HasValue;

    public bool IsValid() => Version == LearningEvaluation.Version && Id != Guid.Empty && Stage is >= 0 and <= 3
        && PreAnswers?.Length == LearningEvaluation.Pre.Length && PreAnswers.All(a => a is >= -1 and <= 1)
        && PostAnswers?.Length == LearningEvaluation.Post.Length && PostAnswers.All(a => a is >= -1 and <= 1)
        && SusAnswers?.Length == 10 && SusAnswers.All(a => a is >= 0 and <= 5)
        && (Stage == 0 || LearningEvaluation.Score(LearningEvaluation.Pre, PreAnswers).HasValue)
        && (Stage < 3 || LearningEvaluation.Score(LearningEvaluation.Post, PostAnswers).HasValue);
}
