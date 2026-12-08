using Gadfly.Assessment;
using Gadfly.Engine;
using Gadfly.Socrates;
using Gadfly.Socrates.Mock;
using Gadfly.Sources;
using Gadfly.Sources.Grading;
using Gadfly.Tests.Engine;
using Gadfly.Tests.Fakes;
using NUnit.Framework;

namespace Gadfly.Tests.Grading;

/// <summary>
/// What a language's calibration changes downstream of the release rule (GAD-T1058): the objective grader leaves the
/// cross-lingual review flag off but keeps the cross-lingual rule in the prompt, and the exam engine's judge stops sending every
/// judgment of a non-English attempt to a human. Uncalibrated stays as it was. Scripted and mock panels only.
/// </summary>
[TestFixture]
public class CrossLingualCalibratedTests
{
    private static readonly Guid R1 = Guid.NewGuid(), R2 = Guid.NewGuid();

    private static GradingObjective Objective() =>
        new("calvin", "The Calvin cycle", null, 100m, AiObjectiveGrader.DefaultCriteria(), "Calvin cycle", "Carbon fixation in the stroma.");

    private static List<EvidenceItem> Evidence() =>
    [
        new(R1, 1, "¿Dónde ocurre el ciclo de Calvin?", "Ocurre en el estroma del cloroplasto.", VerificationState.Confirmed),
        new(R2, 2, "¿Por qué se detiene en la oscuridad?", "Sin luz no hay ATP ni NADPH de las reacciones luminosas.", VerificationState.Confirmed),
    ];

    private const string Vote = """
        {"criteria":[
          {"criterion":"Factual knowledge","level":4,"rationale":"facts","evidence":[1]},
          {"criterion":"Conceptual understanding","level":4,"rationale":"concepts","evidence":[2]},
          {"criterion":"Logical reasoning","level":4,"rationale":"reasoning","evidence":[1,2]},
          {"criterion":"Application","level":4,"rationale":"application","evidence":[2]}],
         "explanation":"Overall explanation.","misconceptions":[],"ambiguities":[]}
        """;

    private static async Task<(AiObjectiveEvaluation Result, string Prompt)> Grade(string language, bool calibrated)
    {
        var panel = new GradingPanel(("a", Vote), ("b", Vote));
        var result = await new AiObjectiveGrader(panel).GradeAsync(new ObjectiveGradingInput(Objective(), Evidence(), Language: language, CrossLingualCalibrated: calibrated));
        Assert.That(panel.Prompts, Has.Count.EqualTo(1));
        return (result, panel.Prompts[0]);
    }

    // ------------------------------------------------------------------ AiObjectiveGrader

    [TestCase(ExamLanguage.Spanish)]
    [TestCase(ExamLanguage.Korean)]
    public async Task AnUncalibratedLanguage_KeepsTheReviewFlagAndTheRule(string language)
    {
        var (result, prompt) = await Grade(language, calibrated: false);
        Assert.That(result.ReviewFlags, Does.Contain(ReviewFlags.CrossLingual));
        Assert.That(prompt, Does.Contain(AiObjectiveGrader.CrossLingualRule(language)));
    }

    [TestCase(ExamLanguage.Spanish)]
    [TestCase(ExamLanguage.Korean)]
    public async Task ACalibratedLanguage_DropsTheReviewFlag_ButKeepsTheRuleInThePrompt(string language)
    {
        var (result, prompt) = await Grade(language, calibrated: true);
        Assert.That(result.ReviewFlags, Does.Not.Contain(ReviewFlags.CrossLingual));
        Assert.That(prompt, Does.Contain(AiObjectiveGrader.CrossLingualRule(language)));
        Assert.That(result.Level, Is.Not.EqualTo(MasteryLevel.InsufficientEvidence), "the panel was asked and its votes counted");
    }

    [Test]
    public async Task Calibration_ChangesOnlyTheFlag_NotThePromptOrTheGrade()
    {
        var (held, heldPrompt) = await Grade(ExamLanguage.Spanish, calibrated: false);
        var (released, releasedPrompt) = await Grade(ExamLanguage.Spanish, calibrated: true);
        // The grader lists the criteria in a different order on each call, so compare the prompts line by line, unordered.
        static string[] Lines(string prompt) => [.. prompt.Split('\n').Select(l => l.TrimEnd('\r')).Order(StringComparer.Ordinal)];
        Assert.That(Lines(releasedPrompt), Is.EqualTo(Lines(heldPrompt)));
        Assert.That(released.Level, Is.EqualTo(held.Level));
        Assert.That(released.Score, Is.EqualTo(held.Score));
        Assert.That(held.ReviewFlags.Except(released.ReviewFlags), Is.EqualTo(new[] { ReviewFlags.CrossLingual }));
        Assert.That(released.ReviewFlags.Except(held.ReviewFlags), Is.Empty);
    }

    [Test]
    public async Task AnEnglishAttempt_HasNeitherTheFlagNorTheRule_WhateverCalibratedSays()
    {
        foreach (var calibrated in new[] { false, true })
        {
            var (result, prompt) = await Grade(ExamLanguage.English, calibrated);
            Assert.That(result.ReviewFlags, Does.Not.Contain(ReviewFlags.CrossLingual), $"calibrated: {calibrated}");
            Assert.That(prompt, Does.Not.Contain("Language: the answers are in"), $"calibrated: {calibrated}");
        }
    }

    // ------------------------------------------------------------------ SourceMaterialSubject.ForLanguage and the engine's judge

    private static readonly AttemptLanguage Korean = new(ExamLanguage.Korean, ExamLanguage.Korean);
    private const string KoreanAnswer = "광합성은 식물이 빛 에너지를 이용해서 이산화탄소와 물로 포도당을 만드는 과정이에요. 왜냐하면 엽록체가 빛을 흡수하기 때문이에요.";

    [Test]
    public void ForLanguage_CarriesTheCalibration_AndDefaultsToTheHold()
    {
        var biology = EngineKit.Biology();
        Assert.That(biology.CrossLingualCalibrated, Is.False);

        var held = biology.ForLanguage(Korean);
        Assert.That(held.Language, Is.EqualTo(Korean));
        Assert.That(held.CrossLingualCalibrated, Is.False);

        var calibrated = biology.ForLanguage(Korean, crossLingualCalibrated: true);
        Assert.That(calibrated.Language, Is.EqualTo(Korean));
        Assert.That(calibrated.CrossLingualCalibrated, Is.True);

        Assert.That(calibrated.ForLanguage(Korean, crossLingualCalibrated: true), Is.SameAs(calibrated), "nothing changed: the same subject");
        var heldAgain = calibrated.ForLanguage(Korean);
        Assert.That(heldAgain, Is.Not.SameAs(calibrated), "the calibration is not kept when the caller does not say it still holds");
        Assert.That(heldAgain.CrossLingualCalibrated, Is.False);
        Assert.That(held.ForLanguage(Korean, crossLingualCalibrated: true).CrossLingualCalibrated, Is.True);
    }

    private static async Task<AnswerJudgment> JudgeKoreanAnswer(bool calibrated)
    {
        var engine = await SourceExamEngine.StartAsync(new MockVotingClient(), EngineKit.Biology().ForLanguage(Korean, calibrated),
            new SessionPolicy { ConceptIds = ["photosynthesis"] }, new ManualClock(EngineKit.T0));
        engine.AssessTextStyle = false;
        engine.LiveTurnModel = new MockLiveTurnModel();
        var first = await engine.NextQuestionAsync();
        Assert.That(first, Is.Not.Null);
        Assert.That(LanguageText.HasHangul(first!.Question), Is.True, "calibrated or not, the exam is still held in Korean");
        var judged = await engine.SubmitAnswerAsync(new Answer { Text = KoreanAnswer, CompletedAt = EngineKit.T0.AddSeconds(30) });
        Assert.That(judged.Judgment, Is.Not.Null);
        return judged.Judgment!;
    }

    [Test]
    public async Task ACalibratedKoreanSession_JudgesWithoutTheCrossLingualNote_OrTheBlanketHumanReview()
    {
        var held = await JudgeKoreanAnswer(calibrated: false);
        Assert.That(held.NeedsHumanReview, Is.True);
        Assert.That(held.Summary, Does.StartWith(PanelAnswerJudge.CrossLingualNote));

        var released = await JudgeKoreanAnswer(calibrated: true);
        Assert.That(released.Summary, Does.Not.Contain(PanelAnswerJudge.CrossLingualNote));
        // What is left is the judge's ordinary rule (the answer is not addressed to the grader): low agreement only.
        Assert.That(released.NeedsHumanReview, Is.EqualTo(released.Agreement < new PanelAnswerJudge(new MockVotingClient()).ReviewBelowAgreement));
        Assert.That(released.OverallScore, Is.EqualTo(held.OverallScore), "the calibration changes who must approve, never the score");
        Assert.That(held.Summary, Is.EqualTo(PanelAnswerJudge.CrossLingualNote + released.Summary));
    }
}
