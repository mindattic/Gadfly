using System.Text.Json;
using Gadfly.Engine;
using Gadfly.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Gadfly.Server.Analytics;

// Ending analytics (GAD-T1104; ElenchusAtScale 5.3.3 and 7.3). An examination ends when its conversation reaches a natural
// conclusion; the question limits are only a safety net. Whether that holds in practice is measured here, per examination and
// per assignment: how deep each line of inquiry ran (questions on the objective) and how each one closed, on an outcome of the
// questioning (sufficient evidence, or aporia) or cut off by a safety net (the per-objective or session question limit, or the
// examiner leaving it to keep questions for others). Every figure is recomputed from each ended session's stored transcript with
// the engine's own ObjectiveAssessor, as the planner read it; contradictions the detector found are not stored with the
// transcript, so a line the planner held open for a pending contradiction can read here as closed on its evidence. No student is
// named and nothing reaches a grade.

/// <summary>How one line of inquiry (one objective in one session) ended.</summary>
public enum LineEnding
{
    /// <summary>Closed on its evidence (Sufficient, or inconclusive after the student twice said they did not know).</summary>
    Outcome,
    /// <summary>Closed in aporia: an honest "I don't know", twice, at or below the aporia threshold.</summary>
    Aporia,
    /// <summary>Closed by a safety net before reaching a conclusion.</summary>
    CutOff,
    /// <summary>Never asked about: the session ended before the examiner reached it.</summary>
    NotReached,
}

/// <summary>One line of inquiry in one ended session.</summary>
public sealed record EndingLine(Guid ExamId, Guid AssignmentId, Guid SessionId, string ObjectiveKey, string Objective, int Depth, LineEnding Ending);

/// <summary>
/// One row of the ending analytics: lines of inquiry that were questioned (<see cref="Lines"/>), how deep they ran, and how many
/// closed on an outcome (aporia included), in aporia, or cut off; objectives never reached are counted apart.
/// </summary>
public sealed record EndingRow(string ExamTitle, string Label, int Sessions, int Lines, double? MeanDepth, int MaxDepth,
    int ClosedOnOutcome, int Aporia, int CutOff, int NotReached)
{
    /// <summary>Share of questioned lines closed on an outcome of the questioning (aporia included).</summary>
    public double? OutcomeShare => Lines == 0 ? null : ClosedOnOutcome / (double)Lines;
    /// <summary>Share of questioned lines cut off by a safety net.</summary>
    public double? CutOffShare => Lines == 0 ? null : CutOff / (double)Lines;
}

/// <summary>The ending analytics of a scope: per examination, per objective within it, and per assignment.</summary>
public sealed record EndingReport(IReadOnlyList<EndingRow> ByExam, IReadOnlyList<EndingRow> ByObjective, IReadOnlyList<EndingRow> ByAssignment, int Sessions)
{
    public static readonly EndingReport Empty = new([], [], [], 0);
}

public static class EndingAnalytics
{
    public const string Caveat =
        "An examination should end on what the questioning found, not on a limit. Depth is the number of questions on one line of " +
        "inquiry (one objective in one session). \"Closed on an outcome\" means the line reached sufficient evidence or closed in " +
        "aporia (the student twice said honestly that they did not know); \"cut off\" means a safety net closed it first: the " +
        "question limit, or the examiner leaving it inconclusive to keep questions for other objectives. A high cut-off share says " +
        "the limits are too tight for the exam, not that students understand less. Recomputed from each ended session's transcript.";

    /// <summary>Reads the ended sessions' transcripts and summarizes them.</summary>
    /// <param name="sessions">Ended sessions: id, exam, assignment.</param>
    public static async Task<EndingReport> BuildAsync(GadflyDbContext db, Guid organizationId,
        IReadOnlyList<(Guid Id, Guid ExamId, Guid AssignmentId)> sessions, IReadOnlyDictionary<Guid, string> examTitles,
        IReadOnlyDictionary<Guid, DateTimeOffset> assignedAt, CancellationToken ct = default)
    {
        var placed = sessions.ToDictionary(s => s.Id);
        var lines = new List<EndingLine>();
        foreach (var chunk in placed.Keys.Chunk(200))
        {
            var stored = await db.ExamSessions.AsNoTracking()
                .Where(s => s.OrganizationId == organizationId && chunk.Contains(s.Id) && s.TranscriptJson != null)
                .Select(s => new { s.Id, s.TranscriptJson }).ToListAsync(ct);
            foreach (var row in stored)
            {
                SocraticSession transcript;
                try { transcript = SessionTranscriptSerializer.Deserialize(row.TranscriptJson!); }
                catch (JsonException) { continue; }
                var s = placed[row.Id];
                lines.AddRange(Read(s.ExamId, s.AssignmentId, s.Id, transcript));
            }
        }
        return Summarize(lines, examTitles, assignedAt);
    }

    /// <summary>The lines of inquiry of one ended transcript (none when it has not ended or asked nothing).</summary>
    public static IReadOnlyList<EndingLine> Read(Guid examId, Guid assignmentId, Guid sessionId, SocraticSession transcript)
    {
        if (!transcript.IsEnded || transcript.Turns.Count == 0) return [];
        var objectives = ExamObjectives.Resolve(transcript.Policy, transcript.Turns.Select(t => t.ConceptId).Distinct(StringComparer.Ordinal));
        var list = new List<EndingLine>();
        foreach (var o in objectives)
        {
            var depth = ObjectiveAssessor.TurnsOn(transcript, o.Key).Count;
            LineEnding ending;
            if (depth == 0) ending = LineEnding.NotReached;
            else
            {
                var a = ObjectiveAssessor.Assess(transcript, o);
                ending = a.ClosedInAporia ? LineEnding.Aporia : a.CutOff ? LineEnding.CutOff : LineEnding.Outcome;
            }
            list.Add(new EndingLine(examId, assignmentId, sessionId, o.Key, string.IsNullOrWhiteSpace(o.Title) ? o.Key : o.Title, depth, ending));
        }
        return list;
    }

    /// <summary>Rows per examination, per objective within an examination, and per assignment.</summary>
    public static EndingReport Summarize(IReadOnlyList<EndingLine> lines, IReadOnlyDictionary<Guid, string> examTitles,
        IReadOnlyDictionary<Guid, DateTimeOffset> assignedAt)
    {
        string Exam(Guid id) => examTitles.GetValueOrDefault(id, "(unknown assessment)");
        var byExam = lines.GroupBy(l => l.ExamId).Select(g => Row(Exam(g.Key), "(all objectives)", g.ToList()))
            .OrderBy(r => r.ExamTitle, StringComparer.OrdinalIgnoreCase).ToList();
        var byObjective = lines.GroupBy(l => (l.ExamId, l.ObjectiveKey))
            .Select(g => Row(Exam(g.Key.ExamId), g.First().Objective, g.ToList()))
            .OrderBy(r => r.ExamTitle, StringComparer.OrdinalIgnoreCase).ThenByDescending(r => r.CutOffShare ?? 0).ThenBy(r => r.Label).ToList();
        // An assignment is one student's: it is labelled by when it was assigned and a short reference, never the student's name.
        var byAssignment = lines.GroupBy(l => (l.ExamId, l.AssignmentId))
            .Select(g => (At: assignedAt.TryGetValue(g.Key.AssignmentId, out var at) ? at : (DateTimeOffset?)null,
                Row: Row(Exam(g.Key.ExamId), AssignmentLabel(g.Key.AssignmentId, assignedAt), g.ToList())))
            .OrderBy(x => x.Row.ExamTitle, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.At).ThenBy(x => x.Row.Label)
            .Select(x => x.Row).ToList();
        return new EndingReport(byExam, byObjective, byAssignment, lines.Select(l => l.SessionId).Distinct().Count());
    }

    public static string AssignmentLabel(Guid assignmentId, IReadOnlyDictionary<Guid, DateTimeOffset> assignedAt) =>
        (assignedAt.TryGetValue(assignmentId, out var at) ? $"Assigned {at.UtcDateTime:yyyy-MM-dd}, " : "") + $"ref {assignmentId.ToString("N")[..8]}";

    private static EndingRow Row(string exam, string label, IReadOnlyList<EndingLine> lines)
    {
        var questioned = lines.Where(l => l.Ending != LineEnding.NotReached).ToList();
        var aporia = questioned.Count(l => l.Ending == LineEnding.Aporia);
        return new EndingRow(exam, label, lines.Select(l => l.SessionId).Distinct().Count(), questioned.Count,
            questioned.Count == 0 ? null : questioned.Average(l => l.Depth), questioned.Count == 0 ? 0 : questioned.Max(l => l.Depth),
            questioned.Count(l => l.Ending == LineEnding.Outcome) + aporia, aporia, questioned.Count(l => l.Ending == LineEnding.CutOff),
            lines.Count(l => l.Ending == LineEnding.NotReached));
    }
}
