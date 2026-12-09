using Gadfly.Engine;
using Gadfly.Server.Data;
using Gadfly.Server.Transcripts;
using Gadfly.Socrates.Mock;
using Gadfly.Sources;
using Gadfly.Tests.Engine;
using Gadfly.Tests.Fakes;
using NUnit.Framework;

namespace Gadfly.Tests.Server;

/// <summary>
/// Clarification exchanges reach the transcript (GAD-T1087): the rewordings a student asked for and their questions to the examiner
/// are read from the saved conversation, shown in order under their question, and marked as not an answer.
/// </summary>
[TestFixture]
public sealed class TranscriptRepairTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Org = Guid.NewGuid();
    private const string Reworded = "Put simply, what does the plant do with light?";
    private const string Asked = "What do you mean by energy?";
    private const string Reply = "I mean what the light gives the plant. Does that make sense?";

    private static async Task<TranscriptSource> SourceAsync(bool withRepairs)
    {
        var engine = await SourceExamEngine.StartAsync(new MockVotingClient(), EngineKit.Biology(),
            new SessionPolicy { ConceptIds = ["photosynthesis"] }, new ManualClock(EngineKit.T0));
        var open = await engine.NextQuestionAsync();
        if (withRepairs)
        {
            engine.Session.RecordRephrasing(Reworded);
            engine.Session.RecordStudentQuestion(new StudentExchange(Asked, Reply, LeakGuardResult.Safe, StudentExchangeKind.Explained));
        }
        var session = new ExamSession
        {
            OrganizationId = Org, ExamId = Guid.NewGuid(), StudentUserId = Guid.NewGuid(), Attempt = 1, State = SessionState.Ended,
            StartedAt = T0, EndedAt = T0.AddMinutes(30), CreatedAt = T0, TranscriptJson = SessionTranscriptSerializer.Serialize(engine.Session),
        };
        return new TranscriptSource
        {
            Session = session,
            Exam = new Exam { OrganizationId = Org, Title = "Cell biology oral", Mode = ExamMode.Voice },
            Turns =
            [
                new SessionTurn
                {
                    OrganizationId = Org, SessionId = session.Id, Index = 0, ConceptKey = "photosynthesis", Move = "Elicit", Question = open!.Question,
                    AskedAt = T0, AnswerText = "The plant makes glucose.", AnswerMode = "text", AnswerCompletedAt = T0.AddSeconds(40),
                },
            ],
        };
    }

    [Test]
    public async Task RepairExchanges_AreOnTheirTurn_InOrder_AndNeverAmongTheAnswers()
    {
        foreach (var audience in Enum.GetValues<TranscriptAudience>())
        {
            var d = TranscriptComposer.Compose(await SourceAsync(withRepairs: true), audience);

            var repairs = d.Turns[0].Repairs;
            Assert.That(repairs, Is.Not.Null, audience.ToString());
            Assert.That(repairs!.Select(r => (r.Kind, r.StudentSaid, r.ExaminerSaid)), Is.EqualTo(new[]
            {
                (RepairExchanges.Rephrasing, (string?)null, Reworded),
                (RepairExchanges.StudentQuestion, (string?)Asked, Reply),
            }));
            Assert.That(d.Turns[0].Responses.Select(r => r.AsRecorded), Has.None.EqualTo(Asked));
        }
    }

    [Test]
    public async Task TheReadableTranscript_MarksThemAsClarification_NotAnAnswer()
    {
        var d = TranscriptComposer.Compose(await SourceAsync(withRepairs: true), TranscriptAudience.Reviewer);
        var text = TranscriptText.Render(d, TranscriptHash.Stamp(d, T0.AddHours(1), "https://gadfly.example"));

        Assert.That(text, Does.Contain(Reworded).And.Contain(Asked).And.Contain(Reply));
        Assert.That(text, Does.Contain(RepairExchanges.Label));
        Assert.That(text.IndexOf(Reworded, StringComparison.Ordinal), Is.LessThan(text.IndexOf(Asked, StringComparison.Ordinal)));
        Assert.That(text.IndexOf(Reply, StringComparison.Ordinal), Is.LessThan(text.IndexOf("The plant makes glucose.", StringComparison.Ordinal)));
        Assert.That(TranscriptJson.Render(d, TranscriptHash.Stamp(d, T0, "https://gadfly.example")), Does.Contain("\"repairs\""));
    }

    [Test]
    public async Task ATranscriptWithoutAny_IsUnchanged_AndRemovedWordsStayRemoved()
    {
        var plain = TranscriptComposer.Compose(await SourceAsync(withRepairs: false), TranscriptAudience.Reviewer);
        Assert.That(plain.Turns[0].Repairs, Is.Null);
        Assert.That(TranscriptHash.Canonical(plain), Does.Not.Contain("repairs"), "the content hash of a transcript with no repair exchange does not move");

        var redacted = await SourceAsync(withRepairs: true);
        redacted.Session.RedactedAt = T0.AddDays(30);
        Assert.That(RepairExchanges.ByTurn(redacted.Session), Is.Empty);
        Assert.That(RepairExchanges.ByTurn(new ExamSession { TranscriptJson = "not json" }), Is.Empty);
    }
}
