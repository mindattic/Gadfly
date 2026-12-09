using Gadfly.Engine;
using Gadfly.Socrates;
using Gadfly.Socrates.Mock;
using Gadfly.Sources;
using Gadfly.Tests.Fakes;
using NUnit.Framework;

namespace Gadfly.Tests.Engine;

/// <summary>
/// Conversational repair (GAD-T1080): "I don't understand", "say that again", "pardon?" and their Korean and Spanish forms reach the
/// QUESTION/ANSWER check instead of being judged as the answer; an ordinary answer never does; a bare "give me a moment" gets
/// "take your time" and leaves the question open.
/// </summary>
[TestFixture]
public class RepairPhraseTests
{
    // ------------------------------------------------------------------ the gate

    [TestCase("I don't understand.")]
    [TestCase("Sorry, I didn't catch that")]
    [TestCase("I'm confused")]
    [TestCase("What do you mean")]
    [TestCase("no entiendo")]
    [TestCase("No comprendo, perdón")]
    [TestCase("이해가 안 돼요")]
    [TestCase("잘 못 들었어요")]
    public void NotUnderstanding_MayBeAQuestionToTheExaminer(string said) =>
        Assert.That(QuestionGenerator.MayAskExaminer(said), Is.True, said);

    [TestCase("Say that again")]
    [TestCase("Please repeat that")]
    [TestCase("One more time")]
    [TestCase("Once more please")]
    [TestCase("Come again")]
    [TestCase("otra vez por favor")]
    [TestCase("Repítalo")]
    [TestCase("한 번 더요")]
    [TestCase("다시 한 번 말씀해 주세요")]
    public void AskingForARepeat_MayBeAQuestionToTheExaminer(string said) =>
        Assert.That(QuestionGenerator.MayAskExaminer(said), Is.True, said);

    [TestCase("Slower please")]
    [TestCase("Can you slow down")]
    [TestCase("Put it another way")]
    [TestCase("In simpler words please")]
    [TestCase("más despacio")]
    [TestCase("de otra manera")]
    [TestCase("천천히 말씀해 주세요")]
    [TestCase("다른 말로 해 주세요")]
    public void AskingForSlowerOrAnotherWay_MayBeAQuestionToTheExaminer(string said) =>
        Assert.That(QuestionGenerator.MayAskExaminer(said), Is.True, said);

    [TestCase("Pardon?")]
    [TestCase("What?")]
    [TestCase("¿Cómo?")]
    [TestCase("네?")]
    [TestCase("Pardon")]
    [TestCase("Sorry")]
    [TestCase("Perdón")]
    [TestCase("뭐라고요")]
    public void OneWordRepairs_MayBeAQuestionToTheExaminer(string said) =>
        Assert.That(QuestionGenerator.MayAskExaminer(said), Is.True, said);

    [TestCase("The plant uses light to make glucose from carbon dioxide and water.")]
    [TestCase("Chlorophyll")]
    [TestCase("I don't know")]
    [TestCase("La planta produce glucosa")]
    [TestCase("식물이 빛으로 포도당을 만들어요")]
    [TestCase("")]
    public void AnOrdinaryAnswer_IsNeverSentToTheCheck(string said) =>
        Assert.That(QuestionGenerator.MayAskExaminer(said), Is.False, said);

    [Test]
    public void ALooseRepairCue_OnlyCountsInAShortUtterance()
    {
        var longAnswer = "I don't understand every step, but the plant takes in light and carbon dioxide and it makes glucose and oxygen in the leaf.";
        Assert.That(LanguageText.WordCount(longAnswer), Is.GreaterThan(QuestionGenerator.MaxRepairCueWords));
        Assert.That(QuestionGenerator.MayAskExaminer(longAnswer), Is.False);
    }

    // ------------------------------------------------------------------ hold phrases

    [TestCase("Give me a moment")]
    [TestCase("Um, let me think.")]
    [TestCase("Hold on, one second please")]
    [TestCase("Can I have a minute?")]
    [TestCase("Un momento, por favor")]
    [TestCase("Déjeme pensar")]
    [TestCase("잠깐만요")]
    [TestCase("생각 좀 해볼게요")]
    public void ABareRequestForTime_IsAHold(string said) => Assert.That(LanguageText.AsksForTime(said), Is.True, said);

    [TestCase("Let me think, it's the chloroplast")]
    [TestCase("Wait, is it the light reaction?")]
    [TestCase("Un momento la planta absorbe luz")]
    [TestCase("잠시 후에 포도당이 만들어져요")]
    [TestCase("The plant needs a moment of light")]
    public void AHoldPhraseWithAnythingElse_IsNotAHold(string said) => Assert.That(LanguageText.AsksForTime(said), Is.False, said);

    [Test]
    public async Task AHold_GetsTakeYourTime_InTheExamLanguage_AndTheQuestionStaysOpen()
    {
        foreach (var (language, said) in new[] { (ExamLanguage.English, "Give me a moment"), (ExamLanguage.Korean, "잠깐만요"), (ExamLanguage.Spanish, "Un momento") })
        {
            var engine = await StartAsync(new AttemptLanguage(language, language));
            var open = await engine.NextQuestionAsync();

            var exchange = await engine.AnswerStudentQuestionAsync(said);

            Assert.That(exchange, Is.Not.Null, said);
            Assert.That(exchange!.Reply, Is.EqualTo(QuestionGenerator.TakeYourTime(language)));
            Assert.That(engine.Session.OpenTurn, Is.Not.Null, "nothing was judged");
            Assert.That(engine.Session.OpenTurn!.Question, Is.EqualTo(open!.Question));
            Assert.That(engine.Session.OpenTurn.Answer, Is.Null);
        }
        Assert.That(QuestionGenerator.TakeYourTime(ExamLanguage.Korean), Does.Match("[가-힣]"));
        Assert.That(LanguageText.LooksSpanish(QuestionGenerator.TakeYourTime(ExamLanguage.Spanish)), Is.True);
    }

    [Test]
    public async Task Holds_DoNotUseUpTheTurnsQuestionsToTheExaminer()
    {
        var engine = await StartAsync(new AttemptLanguage(ExamLanguage.English, ExamLanguage.English));
        await engine.NextQuestionAsync();
        for (var i = 0; i <= SourceExamEngine.MaxStudentQuestionsPerTurn; i++)
            Assert.That(await engine.AnswerStudentQuestionAsync("Let me think"), Is.Not.Null);

        var asked = await engine.AnswerStudentQuestionAsync("What do you mean by that?");

        Assert.That(asked, Is.Not.Null, "a real question after several holds is still answered");
        Assert.That(asked!.Reply, Is.Not.EqualTo(QuestionGenerator.TakeYourTime(ExamLanguage.English)));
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
