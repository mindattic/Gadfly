using Gadfly.Engine;
using Gadfly.Socrates;
using Gadfly.Socrates.Mock;
using Gadfly.Sources;
using Gadfly.Tests.Fakes;
using NUnit.Framework;

namespace Gadfly.Tests.Engine;

/// <summary>
/// The clarifying conversation never swallows an answer (GAD-T1081): after an explanation only a bare "yes" or "no" is read as
/// "understood" or "still confused"; an answer is judged once, with no compulsory restatement; a question past the turn's limit
/// gets a spoken line instead of being judged; the examiner's fixed lines carry no praise.
/// </summary>
[TestFixture]
public class ClarifyingFlowTests
{
    private const string Explanation = "I am asking what the plant does with the light it takes in. Does that make sense?";

    [TestCase("Yes")]
    [TestCase("Okay, got it.")]
    [TestCase("Yes, I understand, thank you")]
    [TestCase("Yes I do")]
    [TestCase("Sí, entiendo")]
    [TestCase("네, 이해했어요")]
    public void ABareAcknowledgement_SaysUnderstood(string said) => Assert.That(QuestionGenerator.SaysUnderstood(said), Is.True, said);

    [TestCase("Yes, it makes glucose")]
    [TestCase("Right, the chloroplast")]
    [TestCase("Okay so light becomes sugar")]
    [TestCase("Sure, carbon dioxide and water")]
    [TestCase("Sí, produce glucosa")]
    [TestCase("네, 포도당을 만들어요")]
    public void AnAnswerThatStartsWithYes_IsNotAnAcknowledgement(string said) => Assert.That(QuestionGenerator.SaysUnderstood(said), Is.False, said);

    [TestCase("No")]
    [TestCase("Not really, sorry")]
    [TestCase("Not sure")]
    [TestCase("I still don't understand")]
    [TestCase("Todavía no")]
    [TestCase("No entiendo")]
    [TestCase("아니요")]
    [TestCase("이해가 안 돼요")]
    public void ABareNo_OrNotUnderstanding_IsStillConfused(string said) => Assert.That(QuestionGenerator.StillConfused(said), Is.True, said);

    [TestCase("No, it is the chloroplast")]
    [TestCase("Not sure, maybe glucose")]
    [TestCase("No light means no sugar")]
    [TestCase("No, produce oxígeno")]
    [TestCase("아니요, 포도당이에요")]
    [TestCase("모르겠어요")]
    public void AnAnswerThatStartsWithNo_IsNotStillConfused(string said) => Assert.That(QuestionGenerator.StillConfused(said), Is.False, said);

    [Test]
    public async Task AfterAnExplanation_ASubstantiveReply_IsTheAnswer()
    {
        var engine = await ExplainedAsync();
        Assert.That(await engine.AnswerStudentQuestionAsync("Yes, the plant turns the light into glucose"), Is.Null);
        Assert.That(await engine.AnswerStudentQuestionAsync("No, it stores the light as sugar"), Is.Null);
        Assert.That(engine.Session.OpenTurn!.StudentQuestions, Has.Count.EqualTo(1), "neither was recorded as part of the clarifying conversation");
    }

    [Test]
    public async Task AfterUnderstood_TheQuestionIsHandedBack_AndTheNextReplyIsJudgedOnce()
    {
        var engine = await ExplainedAsync();
        var open = engine.Session.OpenTurn!;

        var understood = await engine.AnswerStudentQuestionAsync("Yes, I understand");

        Assert.That(understood, Is.Not.Null);
        Assert.That(understood!.Kind, Is.EqualTo(StudentExchangeKind.Understood));
        Assert.That(understood.Reply, Is.EqualTo(QuestionGenerator.InviteAnswer(open.Question, ExamLanguage.English)));
        Assert.That(understood.Reply, Does.Contain(open.Question));
        // No restatement is asked for (GAD-T1081); the question itself may say "in your own words".
        Assert.That(understood.Reply.Replace(open.Question, ""), Does.Not.Contain("own words"));
        Assert.That(await engine.AnswerStudentQuestionAsync("The plant turns light into glucose"), Is.Null, "no compulsory restatement: this is the answer");
    }

    [Test]
    public async Task ABareNo_AfterAnExplanation_IsExplainedAgain_NotJudged()
    {
        var engine = await ExplainedAsync();
        Assert.That(await engine.AnswerStudentQuestionAsync("No"), Is.Not.Null);
        Assert.That(engine.Session.OpenTurn!.Answer, Is.Null);
    }

    [Test]
    public async Task PastTheLimit_AQuestionGetsTheFixedLine_AndAnAnswerIsStillJudged()
    {
        foreach (var language in new[] { ExamLanguage.English, ExamLanguage.Korean, ExamLanguage.Spanish })
        {
            var engine = await StartAsync(new AttemptLanguage(language, language));
            var open = await engine.NextQuestionAsync();
            for (var i = 0; i < SourceExamEngine.MaxStudentQuestionsPerTurn; i++)
                engine.Session.RecordStudentQuestion(new StudentExchange("What do you mean?", QuestionGenerator.HandBack(open!.Question, language), LeakGuardResult.Skipped));

            var again = await engine.AnswerStudentQuestionAsync("What do you mean by that?");

            Assert.That(again, Is.Not.Null, "spoken to, not silently judged");
            Assert.That(again!.Reply, Is.EqualTo(QuestionGenerator.AnswerAsBestYouCan(language)));
            Assert.That(engine.Session.OpenTurn, Is.Not.Null);
            Assert.That(engine.Session.OpenTurn!.Answer, Is.Null);
            Assert.That(await engine.AnswerStudentQuestionAsync("The plant turns light into glucose"), Is.Null);
        }
    }

    [Test]
    public void TheExaminersFixedLines_CarryNoPraise()
    {
        foreach (var language in new[] { ExamLanguage.English, ExamLanguage.Korean, ExamLanguage.Spanish })
        {
            var lines = new[]
            {
                QuestionGenerator.HandBack("Q?", language), QuestionGenerator.InviteAnswer("Q?", language),
                QuestionGenerator.AnswerAsBestYouCan(language), QuestionGenerator.TakeYourTime(language),
            };
            foreach (var line in lines)
                Assert.That(line, Does.Not.Match(@"(?i)\bgood\b|\bfair\b|\bgreat\b|thank|좋은|좋아요|고마워|muy bien|justa|gracias"), line);
        }
        Assert.That(LanguageText.HasHangul(QuestionGenerator.AnswerAsBestYouCan(ExamLanguage.Korean)), Is.True);
        Assert.That(LanguageText.LooksSpanish(QuestionGenerator.AnswerAsBestYouCan(ExamLanguage.Spanish)), Is.True);
    }

    [Test]
    public async Task SayItAnotherWay_Twice_RecordsBothRewordings()
    {
        var engine = await StartAsync(new AttemptLanguage(ExamLanguage.English, ExamLanguage.English));
        await engine.NextQuestionAsync();
        Assert.That(await engine.RephraseAsync(), Is.Not.Null);
        Assert.That(await engine.RephraseAsync(), Is.Not.Null);
        Assert.That(engine.Session.OpenTurn!.Rephrasings, Has.Count.EqualTo(2));
    }

    private static async Task<SourceExamEngine> ExplainedAsync()
    {
        var engine = await StartAsync(new AttemptLanguage(ExamLanguage.English, ExamLanguage.English));
        await engine.NextQuestionAsync();
        engine.Session.RecordStudentQuestion(new StudentExchange("What do you mean?", Explanation, LeakGuardResult.Safe, StudentExchangeKind.Explained));
        return engine;
    }

    private static async Task<SourceExamEngine> StartAsync(AttemptLanguage language)
    {
        var engine = await SourceExamEngine.StartAsync(new MockVotingClient(), EngineKit.Biology().ForLanguage(language),
            new SessionPolicy { ConceptIds = ["photosynthesis"] }, new ManualClock(EngineKit.T0));
        engine.AssessTextStyle = false;
        engine.LiveTurnModel = new MockLiveTurnModel();
        return engine;
    }
}
