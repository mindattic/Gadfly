using Gadfly.Engine;
using Gadfly.Server.Data;

namespace Gadfly.Server.Transcripts;

/// <summary>
/// One clarification exchange on a question (GAD-T1087): the examiner said the question another way at the student's request
/// (<see cref="StudentSaid"/> is null: the student pressed "say it another way"), or the student asked the examiner something, or
/// for time, instead of answering, and the examiner replied. Never an answer and never graded.
/// </summary>
public sealed record TranscriptRepair(string Kind, string? StudentSaid, string ExaminerSaid);

/// <summary>
/// The clarification exchanges of a session, read from its saved conversation (<see cref="ExamSession.TranscriptJson"/>:
/// <see cref="Turn.Rephrasings"/> and <see cref="Turn.StudentQuestions"/>), which is the only place they are kept (GAD-T1087).
/// </summary>
public static class RepairExchanges
{
    public const string Rephrasing = "rephrasing", StudentQuestion = "student-question";

    /// <summary>What a reader is told about every such exchange.</summary>
    public const string Label = "clarification exchange, not an answer, not graded";

    /// <summary>
    /// Each turn's exchanges by 0-based turn index; turns without any are absent. Each kind is in the order it happened, rewordings
    /// first (the record keeps no order between the two kinds). Empty when the session's words were removed or it has no saved conversation.
    /// </summary>
    public static IReadOnlyDictionary<int, IReadOnlyList<TranscriptRepair>> ByTurn(ExamSession session)
    {
        var byTurn = new Dictionary<int, IReadOnlyList<TranscriptRepair>>();
        if (session.RedactedAt is not null || string.IsNullOrWhiteSpace(session.TranscriptJson)) return byTurn;
        SocraticSession saved;
        try { saved = SessionTranscriptSerializer.Deserialize(session.TranscriptJson); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or NotSupportedException or ArgumentException) { return byTurn; }
        foreach (var t in saved.Turns)
        {
            var list = t.Rephrasings.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => new TranscriptRepair(Rephrasing, null, r))
                .Concat(t.StudentQuestions.Select(e => new TranscriptRepair(StudentQuestion, e.Asked, e.Reply))).ToList();
            if (list.Count > 0) byTurn[t.Index] = list;
        }
        return byTurn;
    }
}
