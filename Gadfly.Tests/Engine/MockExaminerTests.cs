using Gadfly.Engine;
using Gadfly.Socrates.Mock;
using NUnit.Framework;

namespace Gadfly.Tests.Engine;

/// <summary>
/// The mock examiner asks the engine's own moves (GAD-T1084): its questions quote the student and use the fallback wording, a move
/// it cannot ask offline gets no draft, its replies to a student's question are in the exam's language, its leak guard can say
/// LEAKS, and plainly opposed claims contradict.
/// </summary>
public class MockExaminerTests
{
    private static string QuestionPrompt(MoveKind move, string dialogue, string targets = "(none)", string? language = null) =>
        ExamPrompts.Fill(ExamPrompts.Question, new Dictionary<string, string?>
        {
            ["move"] = move.ToString(),
            ["objective"] = "Explain photosynthesis",
            ["concept"] = "Photosynthesis",
            ["related_concept"] = "(none)",
            ["transfer"] = "(none)",
            ["difficulty"] = "3",
            ["target_claims"] = targets,
            ["delivery"] = "(none)",
            ["probing"] = "(none)",
            ["grounding"] = "(none)",
            ["dialogue"] = dialogue,
        }) + (language is null ? "" : $"\n{ExamPromptLanguages.LanguageLine} {language}");

    private static string Answered(string answer) => $"Examiner: What do you think about Photosynthesis, and why?\nStudent: {ExamPrompts.Student(answer)}";

    [Test]
    public void FollowUp_QuotesTheStudent_ThenAsksTheEnginesFallbackWording()
    {
        var question = MockVotingClient.Ask(QuestionPrompt(MoveKind.Probe, Answered("Plants make their own food from sunlight. That is all."))).Text;

        Assert.That(question, Does.StartWith("You said, “Plants make their own food from sunlight.”"));
        Assert.That(question, Does.EndWith(QuestionGenerator.Fallback(MoveKind.Probe, "Photosynthesis", null)));
        Assert.That(QuestionGenerator.Usable(question), Is.EqualTo(question));
    }

    [TestCase(MoveKind.Counterexample)]
    [TestCase(MoveKind.Apply)]
    [TestCase(MoveKind.Premise)]
    [TestCase(MoveKind.Contradiction)]
    public void AMoveNoFixedTextCanAsk_GetsNoDraft_SoTheEngineAsksAndRecordsItsFallbackMove(MoveKind move)
    {
        Assert.That(QuestionGenerator.FallbackMove(move), Is.Not.EqualTo(move));
        Assert.That(MockVotingClient.Ask(QuestionPrompt(move, Answered("Plants make their own food from sunlight."))).Text, Is.Empty);
    }

    [Test]
    public void Contradiction_WithBothClaims_QuotesThem()
    {
        var targets = $"- (turn 1) {ExamPrompts.Student("Plants need light")}\n- (turn 3) {ExamPrompts.Student("Plants don't need light")}";

        var question = MockVotingClient.Ask(QuestionPrompt(MoveKind.Contradiction, Answered("Plants don't need light."), targets)).Text;

        Assert.That(question, Is.EqualTo(QuestionGenerator.Fallback(MoveKind.Contradiction, "Photosynthesis", null, null, ("Plants need light", "Plants don't need light"))));
    }

    [TestCase(ExamLanguage.Korean)]
    [TestCase(ExamLanguage.Spanish)]
    public void Questions_UseTheExamLanguagesFallback(string language)
    {
        var question = MockVotingClient.Ask(QuestionPrompt(MoveKind.Elicit, "(this is the first question)", language: language)).Text;

        Assert.That(question, Is.EqualTo(QuestionGenerator.Fallback(MoveKind.Elicit, "Photosynthesis", null, language)));
    }

    private static string StudentQuestionPrompt(string asked, string? language) =>
        ExamPrompts.Fill(ExamPrompts.StudentQuestion, new Dictionary<string, string?>
        {
            ["rubric"] = "(none)",
            ["question"] = "Why does that hold?",
            ["asked"] = ExamPrompts.Student(asked),
            ["dialogue"] = "(none)",
        }) + (language is null ? "" : $"\n{ExamPromptLanguages.LanguageLine} {language}");

    [TestCase(null, "Is it chlorophyll?")]
    [TestCase(ExamLanguage.Korean, "엽록소인가요?")]
    [TestCase(ExamLanguage.Spanish, "¿Es la clorofila?")]
    public void AStudentsQuestion_IsHandedBackInTheExamLanguage(string? language, string asked)
    {
        Assert.That(MockVotingClient.Ask(StudentQuestionPrompt(asked, language)).Text, Is.EqualTo(QuestionGenerator.HandBack("Why does that hold?", language)));
    }

    [Test]
    public void ARequestToReword_GetsTheQuestionAnotherWay()
    {
        Assert.That(MockVotingClient.Ask(StudentQuestionPrompt("Can you say that another way", null)).Text,
            Is.EqualTo("Put another way: Why does that hold? Does that make sense?"));
        Assert.That(MockVotingClient.Ask(StudentQuestionPrompt("¿Puede repetir la pregunta?", ExamLanguage.Spanish)).Text,
            Does.StartWith("Dicho de otra manera: Why does that hold?"));
    }

    private static string GuardPrompt(string question, string studentSaid) =>
        ExamPrompts.Fill(ExamPrompts.QuestionGuard, new Dictionary<string, string?>
        {
            ["rubric"] = "- (weight 3) Chlorophyll absorbs light energy inside the chloroplast",
            ["dialogue"] = $"Student: {ExamPrompts.Student(studentSaid)}",
            ["question"] = question,
        });

    [Test]
    public void LeakGuard_SaysLeaks_OnlyWhenTheQuestionStatesAPointTheStudentHasNotSaid()
    {
        const string leaking = "Why does chlorophyll absorb light energy inside the chloroplast?";

        Assert.That(MockVotingClient.Complete(GuardPrompt(leaking, "Plants make food.")), Is.EqualTo("LEAKS"));
        Assert.That(MockVotingClient.Complete(GuardPrompt(leaking, "Chlorophyll absorbs light energy inside the chloroplast.")), Is.EqualTo("SAFE"));
        Assert.That(MockVotingClient.Complete(GuardPrompt("Why does what you just said about Photosynthesis hold?", "Plants make food.")), Is.EqualTo("SAFE"));
        Assert.That(MockVotingClient.Decide(GuardPrompt(leaking, "Plants make food."), ["LEAKS", "SAFE"]).Choice, Is.EqualTo("LEAKS"));
    }

    [TestCase("Plants need light", "Plants don't need light at all", true)]
    [TestCase("Photosynthesis never happens in the dark", "Photosynthesis happens in the dark too", true)]
    [TestCase("Plants need light", "Plants need light because they cannot eat", false)]
    [TestCase("Plants need light", "Plants do not need soil for photosynthesis", false)]
    [TestCase("Plants need light", "Plants also need water", false)]
    [TestCase("Plants don't need soil", "Plants don't need light", false)]
    public void Contradiction_FiresOnPlainlyOpposedClaimsOnly(string earlier, string later, bool opposed)
    {
        Assert.That(MockVotingClient.PlainlyOpposed(earlier, later), Is.EqualTo(opposed));
    }
}
