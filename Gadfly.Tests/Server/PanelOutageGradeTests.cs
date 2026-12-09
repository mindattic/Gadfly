using Gadfly.Assessment;
using Gadfly.Server.Data;
using Gadfly.Server.Grading;
using Gadfly.Sources.Grading;
using NUnit.Framework;

namespace Gadfly.Tests.Server;

/// <summary>GAD-T1077: a failed panel is an outage, never the AI's score.</summary>
[TestFixture]
public sealed class PanelOutageGradeTests
{
    private static LearningObjective Objective() => new() { Id = Guid.NewGuid(), Key = "o1", Title = "Objective", MaxScore = 4, Weight = 1 };

    private static AiObjectiveGrade Ai(LearningObjective o, MasteryLevel level, decimal score, params string[] flags) => new()
    {
        ObjectiveId = o.Id, Level = level, Score = score, MaxScore = o.MaxScore, ReviewFlagsJson = System.Text.Json.JsonSerializer.Serialize(flags),
    };

    private static PolicySnapshot AiOnly() => new() { Rules = new GradingPolicyRules { Mode = GradingMode.AiOnly } };

    [Test]
    public void A_failed_panel_row_is_left_out_of_an_ai_only_grade()
    {
        var o = Objective();
        var failed = Ai(o, MasteryLevel.InsufficientEvidence, 0, ReviewFlags.PanelFailed, ReviewFlags.InsufficientEvidence);

        var (result, excluded) = GradingService.TryCompute(AiOnly(), [(o, failed, null, null)]);

        Assert.That(excluded, Does.Contain("o1"));
        Assert.That(result?.FinalPercent, Is.Null, "an outage must not compute to a 0% grade");
    }

    [Test]
    public void A_genuine_level_0_still_stands_under_ai_only()
    {
        var o = Objective();
        var genuine = Ai(o, MasteryLevel.InsufficientEvidence, 0, ReviewFlags.InsufficientEvidence);

        var (result, excluded) = GradingService.TryCompute(AiOnly(), [(o, genuine, null, null)]);

        Assert.That(excluded, Is.Empty);
        Assert.That(result?.FinalPercent, Is.EqualTo(0m));
    }
}
