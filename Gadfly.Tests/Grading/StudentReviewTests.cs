using Gadfly.Assessment;
using Gadfly.Engine;
using Gadfly.Server.Grading;
using Gadfly.Sources.Grading;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace Gadfly.Tests.Grading;

/// <summary>The written review for the student (GAD-T1078): what its prompt is built from, and what counts as a review.</summary>
[TestFixture]
public class StudentReviewTests
{
    private static readonly StudentReview.Graded[] Graded =
    [
        new("The Calvin cycle", MasteryLevel.Application,
        [
            new CriterionGrade("Response to challenge", AssessmentDimension.Consistency, MasteryLevel.Application, 20m, 25m, "Revised the claim in [7] when shown the dark case.",
                [], ["I would revise that"], [4], false),
            new CriterionGrade("Application", AssessmentDimension.Application, MasteryLevel.InsufficientEvidence, 0m, 25m, "NOT-JUDGED", [], [], [0], false),
        ], ["Thinks the cycle needs light directly"]),
    ];

    [Test]
    public void Prompt_IsAddressedToTheStudent_InTheAttemptLanguage_FromGradesAndVerifiedQuotes()
    {
        var prompt = StudentReview.BuildPrompt("Photosynthesis", "ko", Graded);
        Assert.That(prompt, Does.Contain("addressed to the student").And.Contain("Korean"));
        Assert.That(prompt, Does.Contain(ExamPrompts.Student("I would revise that")).And.Contain("Thinks the cycle needs light directly"));
        Assert.That(prompt, Does.Not.Contain("NOT-JUDGED"), "a criterion with insufficient evidence is not described");
        Assert.That(prompt, Does.Contain("no correct answers").IgnoreCase.And.Contain("no scores").IgnoreCase);
    }

    [Test]
    public void Clean_RejectsAnEmptyOrTinyReply_AndCapsALongOne()
    {
        Assert.That(StudentReview.Clean(null), Is.Null);
        Assert.That(StudentReview.Clean("  ok  "), Is.Null);
        Assert.That(StudentReview.Clean(new string('a', 5000))!.Length, Is.LessThanOrEqualTo(2501));
        Assert.That(StudentReview.Clean("```\nYou argued the stroma point well and held it under challenge.\n```"), Does.StartWith("You argued"));
    }

    [Test]
    public void TheSwitch_DefaultsOn_AndCanBeTurnedOff()
    {
        Assert.That(StudentReview.Enabled(new ConfigurationBuilder().Build()), Is.True);
        var off = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Gadfly:Grading:StudentReview"] = "false" }).Build();
        Assert.That(StudentReview.Enabled(off), Is.False);
    }
}
