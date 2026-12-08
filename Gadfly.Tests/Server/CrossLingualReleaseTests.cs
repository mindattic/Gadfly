using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gadfly.Assessment;
using Gadfly.Engine;
using Gadfly.Server.Data;
using Gadfly.Server.Grading;
using Gadfly.Server.Sessions;
using Gadfly.Server.Tenancy;
using Gadfly.Socrates;
using Gadfly.Sources.Grading;
using Microsoft.Extensions.DependencyInjection;
using MindAttic.Legion;
using NUnit.Framework;

namespace Gadfly.Tests.Server;

/// <summary>
/// The cross-lingual release rule (GAD-T1058) on LocalDB: an exam's attempts in a language leave the review hold only while the
/// exam has an accepted, unexpired, non-mock calibration built in the app from double-marked answers in that language.
/// The test host's panel is always the mock, so the released path runs on a <see cref="PanelModelInventory"/> over a stub
/// service provider whose panel is not the mock and names its models. No provider is ever called.
/// </summary>
[TestFixture]
public class CrossLingualReleaseTests : ServerTest
{
    private static readonly JsonSerializerOptions StoredJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly IReadOnlyDictionary<string, string> Models = new Dictionary<string, string> { ["alpha"] = "alpha-1", ["beta"] = "beta-2" };

    /// <summary>A panel that only says what it is: its models and whether it is the mock. Asking it anything fails the test.</summary>
    private sealed class DescribedPanel(IReadOnlyDictionary<string, string> models, bool isMock) : ISocraticVotingClient, IPanelModels, IPanelInfo
    {
        public IReadOnlyDictionary<string, string> ConfiguredModels => models;
        public bool IsMock => isMock;
        public string Mode => isMock ? PanelModes.Mock : PanelModes.Live;
        public string Reason => "test";
        public Task<VotingResult> AskAsync(string question, string context, Quorum quorum, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<VotingResult> AskWithProfilesAsync(string question, string context, IReadOnlyList<VoterProfile> voters, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DecisionResult> DecideAsync(string question, IReadOnlyList<string> options, string context, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PanelReply>> FanOutAsync(string systemPrompt, string userMessage, int maxTokens = 4096, double temperature = 0.2, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>A panel that names neither its models nor its kind.</summary>
    private sealed class SilentPanel : ISocraticVotingClient
    {
        public Task<VotingResult> AskAsync(string question, string context, Quorum quorum, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<VotingResult> AskWithProfilesAsync(string question, string context, IReadOnlyList<VoterProfile> voters, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DecisionResult> DecideAsync(string question, IReadOnlyList<string> options, string context, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PanelReply>> FanOutAsync(string systemPrompt, string userMessage, int maxTokens = 4096, double temperature = 0.2, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>Only the panel is registered (no SelectedPanel), which is all the inventory reads.</summary>
    private sealed class PanelOnly(ISocraticVotingClient panel) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(ISocraticVotingClient) ? panel : null;
    }

    private static PanelModelInventory Live(IReadOnlyDictionary<string, string>? models = null) => new(new PanelOnly(new DescribedPanel(models ?? Models, isMock: false)));
    private static PanelModelInventory Mock() => new(new PanelOnly(new DescribedPanel(Models, isMock: true)));

    private static List<CalibrationItem> Agreeing(int count = 36) =>
        Enumerable.Range(0, count).Select(i => new CalibrationItem($"item-{i}", i % 6, i % 6, i % 6)).ToList();

    /// <summary>A calibration event written as the service writes it: kept under the id of <paramref name="keptUnder"/>, saying it is of <paramref name="language"/>.</summary>
    private static async Task Store(Seed.ExamWorld w, string? keptUnder, string? language, string source = PanelCalibrationService.SourceDoubleMarking,
        int items = 36, IReadOnlyDictionary<string, string>? models = null, int? promptVersion = null, DateTimeOffset? at = null)
    {
        await using var db = OrgDb(w.Org);
        db.AuditEvents.Add(new AuditEvent
        {
            OrganizationId = w.Org, Action = PanelCalibrationService.EvaluatedAction, EntityType = PanelCalibrationService.EntityType,
            EntityId = PanelCalibrationService.EntityIdFor(w.ExamId, keptUnder),
            AfterJson = JsonSerializer.Serialize(new
            {
                panel = "alpha+beta", report = PanelCalibration.Evaluate(Agreeing(items)), models = models ?? Models, source,
                gradingPromptVersion = promptVersion ?? AiObjectiveGrader.PromptVersion, language,
            }, StoredJson),
            At = at ?? DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync();
    }

    private static async Task<bool> Released(Seed.ExamWorld w, string? language, PanelModelInventory? inventory)
    {
        await using var db = OrgDb(w.Org);
        return await PanelCalibrationService.LanguageReleasedAsync(db, w.Org, w.ExamId, language, inventory, DateTimeOffset.UtcNow, CancellationToken.None);
    }

    // ------------------------------------------------------------------ LanguageReleasedAsync

    [Test]
    public void TheStubInventory_IsALivePanelThatNamesItsModels()
    {
        Assert.That(Live().IsMock, Is.False);
        Assert.That(Live().Current, Is.EqualTo(Models));
        Assert.That(Mock().IsMock, Is.True);
        Assert.That(new PanelModelInventory(new PanelOnly(new SilentPanel())).Current, Is.Null);
    }

    [Test]
    public async Task AnAcceptedDoubleMarkedCalibrationInTheLanguage_ReleasesIt()
    {
        var w = await Seed.ExamAsync();
        await Store(w, ExamLanguage.Spanish, ExamLanguage.Spanish);
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.True);
        Assert.That(await Released(w, "ES", Live()), Is.True, "the language tag is normalized");
    }

    [Test]
    public async Task NoCalibration_KeepsTheHold()
    {
        var w = await Seed.ExamAsync();
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.False);
    }

    [Test]
    public async Task AFailedCalibration_KeepsTheHold()
    {
        var w = await Seed.ExamAsync();
        await Store(w, ExamLanguage.Spanish, ExamLanguage.Spanish, items: 10);   // under 30 answers: recorded, not accepted
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.False);
    }

    [Test]
    public async Task ALaterFailedCalibration_TakesTheReleaseBack()
    {
        var w = await Seed.ExamAsync();
        await Store(w, ExamLanguage.Spanish, ExamLanguage.Spanish, at: DateTimeOffset.UtcNow.AddMinutes(-10));
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.True);
        await Store(w, ExamLanguage.Spanish, ExamLanguage.Spanish, items: 10);
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.False, "the latest calibration is the one in force");
    }

    [Test]
    public async Task AnExpiredCalibration_KeepsTheHold_WhenAModelChanged()
    {
        var w = await Seed.ExamAsync();
        await Store(w, ExamLanguage.Spanish, ExamLanguage.Spanish);
        var changed = new Dictionary<string, string> { ["alpha"] = "alpha-1", ["beta"] = "beta-3" };
        Assert.That(await Released(w, ExamLanguage.Spanish, Live(changed)), Is.False);
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.True, "the same calibration still covers the models it was recorded on");
    }

    [Test]
    public async Task AnExpiredCalibration_KeepsTheHold_WhenTheGradingPromptsChanged()
    {
        var w = await Seed.ExamAsync();
        await Store(w, ExamLanguage.Spanish, ExamLanguage.Spanish, promptVersion: AiObjectiveGrader.PromptVersion + 1);
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.False);
    }

    [Test]
    public async Task AnOldCalibration_StillReleases_AgeAloneDoesNotExpireIt()
    {
        var w = await Seed.ExamAsync();
        await Store(w, ExamLanguage.Spanish, ExamLanguage.Spanish, at: DateTimeOffset.UtcNow.AddDays(-400));
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.True);
    }

    [Test]
    public async Task TheMockPanel_NeverReleases()
    {
        var w = await Seed.ExamAsync();
        await Store(w, ExamLanguage.Spanish, ExamLanguage.Spanish);
        Assert.That(await Released(w, ExamLanguage.Spanish, Mock()), Is.False);

        // The test host itself runs on the mock panel: the inventory the app resolves keeps the hold too.
        await using var scope = Scope(TenantSnapshot.ForOrganization(w.Org));
        var hostInventory = scope.ServiceProvider.GetRequiredService<PanelModelInventory>();
        Assert.That(hostInventory.IsMock, Is.True);
        Assert.That(await Released(w, ExamLanguage.Spanish, hostInventory), Is.False);
    }

    [Test]
    public async Task AnUnknownPanel_NeverReleases()
    {
        var w = await Seed.ExamAsync();
        await Store(w, ExamLanguage.Spanish, ExamLanguage.Spanish);
        Assert.That(await Released(w, ExamLanguage.Spanish, null), Is.False, "no inventory");
        Assert.That(await Released(w, ExamLanguage.Spanish, new PanelModelInventory(new PanelOnly(new SilentPanel()))), Is.False, "models unknown");
    }

    [Test]
    public async Task AnApiSourcedCalibration_KeepsTheHold()
    {
        var w = await Seed.ExamAsync();
        await Store(w, ExamLanguage.Spanish, ExamLanguage.Spanish, source: PanelCalibrationService.SourceApi);
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.False);
    }

    [Test]
    public async Task ACalibrationOfAnotherLanguage_KeepsTheHold()
    {
        var w = await Seed.ExamAsync();
        await Store(w, ExamLanguage.Spanish, ExamLanguage.Spanish);
        Assert.That(await Released(w, ExamLanguage.Korean, Live()), Is.False);
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.True);
    }

    [Test]
    public async Task ACalibrationKeptUnderTheLanguageButSayingAnother_KeepsTheHold()
    {
        var w = await Seed.ExamAsync();
        await Store(w, ExamLanguage.Korean, ExamLanguage.Spanish);
        Assert.That(await Released(w, ExamLanguage.Korean, Live()), Is.False);
        await Store(w, ExamLanguage.Spanish, null);
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.False, "a calibration that names no language releases none");
    }

    [Test]
    public async Task TheExamsOwnCalibration_ReleasesNoLanguage()
    {
        var w = await Seed.ExamAsync();
        await Store(w, null, null);
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.False);
        Assert.That(await Released(w, ExamLanguage.Korean, Live()), Is.False);
    }

    [Test]
    public async Task ACalibrationOfAnotherExam_KeepsTheHold()
    {
        var w = await Seed.ExamAsync();
        var other = await Seed.ExamAsync();
        await Store(other, ExamLanguage.Spanish, ExamLanguage.Spanish);
        Assert.That(await Released(w, ExamLanguage.Spanish, Live()), Is.False);
    }

    [TestCase(ExamLanguage.English)]
    [TestCase("en-US")]
    [TestCase(null)]
    [TestCase("")]
    public async Task English_IsNeverReleased_ThereIsNoHold(string? english)
    {
        var w = await Seed.ExamAsync();
        await Store(w, null, null, source: PanelCalibrationService.SourceDoubleMarking);
        await Store(w, ExamLanguage.Spanish, ExamLanguage.Spanish);
        Assert.That(await Released(w, english, Live()), Is.False);
    }

    // ------------------------------------------------------------------ SessionOrchestrator.FlagCrossLingual

    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The orchestrator's private rule, called as it calls it (Gadfly.Server shows no internals to the tests).</summary>
    private static void Flag(ExamSession session, DateTimeOffset now, bool released)
    {
        var method = typeof(SessionOrchestrator).GetMethod("FlagCrossLingual", BindingFlags.NonPublic | BindingFlags.Static, null,
            [typeof(ExamSession), typeof(DateTimeOffset), typeof(bool)], null);
        Assert.That(method, Is.Not.Null, "SessionOrchestrator.FlagCrossLingual(ExamSession, DateTimeOffset, bool) was renamed or changed shape");
        method!.Invoke(null, [session, now, released]);
    }

    [Test]
    public void AHeldNonEnglishAttempt_IsFlaggedForInstructorReview()
    {
        var session = new ExamSession { Language = ExamLanguage.Spanish };
        Flag(session, T0, released: false);
        Assert.That(session.NeedsInstructorReview, Is.True);
        Assert.That(session.ReviewReason, Is.EqualTo(SessionOrchestrator.CrossLingualReviewReason));
        Assert.That(session.ReviewFlaggedAt, Is.EqualTo(T0));
    }

    [Test]
    public void AReleasedNonEnglishAttempt_IsNotFlagged()
    {
        var session = new ExamSession { Language = ExamLanguage.Spanish };
        Flag(session, T0, released: true);
        Assert.That(session.NeedsInstructorReview, Is.False);
        Assert.That(session.ReviewReason, Is.Null);
        Assert.That(session.ReviewFlaggedAt, Is.Null);
    }

    [Test]
    public void AnEnglishAttempt_IsNeverFlagged()
    {
        var session = new ExamSession { Language = ExamLanguage.English };
        Flag(session, T0, released: false);
        Assert.That(session.NeedsInstructorReview, Is.False);
        Assert.That(session.ReviewReason, Is.Null);
    }

    [Test]
    public void ReleasingAHeldAttempt_ClearsTheCrossLingualFlag()
    {
        var session = new ExamSession { Language = ExamLanguage.Korean };
        Flag(session, T0, released: false);
        Flag(session, T0.AddMinutes(1), released: true);
        Assert.That(session.NeedsInstructorReview, Is.False);
        Assert.That(session.ReviewReason, Is.Null);
        Assert.That(session.ReviewFlaggedAt, Is.Null);
    }

    [Test]
    public void SwitchingAHeldAttemptToEnglish_ClearsTheCrossLingualFlag()
    {
        var session = new ExamSession { Language = ExamLanguage.Korean };
        Flag(session, T0, released: false);
        session.Language = ExamLanguage.English;
        Flag(session, T0.AddMinutes(1), released: false);
        Assert.That(session.NeedsInstructorReview, Is.False);
        Assert.That(session.ReviewReason, Is.Null);
    }

    [Test]
    public void AFlagSetForAnotherReason_Stays_ReleasedOrHeld()
    {
        const string other = "The proctor asked for a second look.";
        foreach (var released in new[] { true, false })
        {
            var session = new ExamSession { Language = ExamLanguage.Spanish, NeedsInstructorReview = true, ReviewReason = other, ReviewFlaggedAt = T0 };
            Flag(session, T0.AddMinutes(5), released);
            Assert.That(session.NeedsInstructorReview, Is.True, $"released: {released}");
            Assert.That(session.ReviewReason, Is.EqualTo(other), $"released: {released}");
            Assert.That(session.ReviewFlaggedAt, Is.EqualTo(T0), $"released: {released}");
        }
    }

    [Test]
    public void FlaggingAHeldAttemptAgain_KeepsTheFirstTime()
    {
        var session = new ExamSession { Language = ExamLanguage.Spanish };
        Flag(session, T0, released: false);
        Flag(session, T0.AddMinutes(9), released: false);
        Assert.That(session.ReviewFlaggedAt, Is.EqualTo(T0));
    }
}
