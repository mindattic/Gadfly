using Gadfly.Engine;
using NUnit.Framework;

namespace Gadfly.Tests.Engine;

/// <summary>GAD-T1031, GAD-T1032: the examiner asks for the student's own view and challenges it; it never asks a factoid.</summary>
[TestFixture]
public class RecallOnlyTests
{
    [TestCase("Who wrote the Republic?")]
    [TestCase("In what year did the treaty end the war?")]
    [TestCase("How many stages does mitosis have?")]
    [TestCase("Name the three branches of government.")]
    [TestCase("Define opportunity cost.")]
    [TestCase("What is the definition of a veil of ignorance?")]
    [TestCase("¿En qué año se firmó el tratado?")]
    [TestCase("¿Quién escribió La República?")]
    public void RecallQuestions_AreRecognized(string question) =>
        Assert.That(QuestionGenerator.IsRecallOnly(question), Is.True);

    [TestCase("What do you think about the veil of ignorance, and why?")]
    [TestCase("How would you define fairness, and what makes that definition hold?")]
    [TestCase("Why does it matter who wrote it, if the argument stands on its own?")]
    [TestCase("You said \"who was in power decided it.\" What shows that it is so?")]
    [TestCase("Suppose the treaty had been signed a year later. What would have changed?")]
    [TestCase("¿Por qué cree que el tratado fue justo?")]
    public void ReasoningQuestions_AreNotRecallOnly(string question) =>
        Assert.That(QuestionGenerator.IsRecallOnly(question), Is.False);

    [Test]
    public void ARecallDraft_IsNotUsable() =>
        Assert.That(QuestionGenerator.Usable("In what year did the Second World War end?"), Is.Empty);

    [Test]
    public void TheOpeningFallback_AsksForTheStudentsOwnView()
    {
        var q = QuestionGenerator.Fallback(MoveKind.Elicit, "justice", null);
        Assert.That(q, Does.Contain("what do you think").And.Contain("why"));
        Assert.That(QuestionGenerator.IsRecallOnly(q), Is.False);
    }

    [Test]
    public void ThePromptForbidsRecallAndOpensOnTheStudentsPosition()
    {
        Assert.That(ExamPrompts.Version, Is.GreaterThanOrEqualTo(14));
        Assert.That(ExamPrompts.Question, Does.Contain("Never ask a recall question"));
        Assert.That(ExamPrompts.Question, Does.Contain("ask what the student thinks"));
    }
}
