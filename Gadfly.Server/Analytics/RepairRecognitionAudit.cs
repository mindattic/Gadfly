using System.Text.Json;
using Gadfly.Engine;
using Gadfly.Server.Data;
using Gadfly.Sources.Verification;
using Microsoft.EntityFrameworkCore;

namespace Gadfly.Server.Analytics;

// Repair-recognition audit (GAD-T1106; ElenchusAtScale Section 5.3.1, Section 7.3, hypothesis H5). When a student speaks, the
// examiner decides whether it is an answer (judged) or a repair: a request to hear the question again, a question to the examiner,
// a request for time (recorded as Turn.StudentQuestions, never judged). A repair taken for an answer is graded as wrong content; an
// answer taken for a repair is never graded. Both errors may fall harder on some speakers (non-native speakers, people who stutter),
// so this audit measures them by group against a person's call on a sampled utterance.
//
// An Owner or Admin draws a seeded sample spread across the system's call, the exam language and the student, and labels each
// utterance repair, answer or unclear. Each label is an audit event ("utterance.repair-labelled", tied to the session): append-only,
// says who labelled it and when, never read by grading, and its JSON is cleared with the rest of the session's words by retention
// and erasure (PrivacyService clears every "utterance." audit event's JSON). A later label replaces an earlier one; an empty one
// withdraws it. Rewordings asked for with the "say it another way" button are not utterances and are never offered.

/// <summary>One student utterance offered for labelling: its key, who said it, what the system took it for, and the exam language.</summary>
public sealed record RepairCandidate(string Key, Guid Student, string SystemCall, string Language);

/// <summary>One utterance as the labelling page would show it.</summary>
public sealed record RepairUtterance(string Key, Guid SessionId, Guid Student, string Language, string SystemCall, int TurnIndex, int? ExchangeIndex,
    string Question, string Said, RepairLabel? Existing);

/// <summary>A stored label: the person's call, the system's call at the time, who labelled it and when.</summary>
public sealed record RepairLabel(string Label, string? SystemCall, Guid? By, DateTimeOffset At);

/// <summary>One labelled utterance as the rate maths reads it.</summary>
public sealed record RepairObservation(Guid Student, string SystemCall, string Label);

/// <summary>One group's rates. Withheld groups (too few students) keep only their name and size.</summary>
public sealed record RepairGroupStats(string Group, int Students, int Labelled, int Unclear, int HumanRepairs, int MissedRepairs,
    int HumanAnswers, int AnswersTakenForRepairs, bool Reportable)
{
    /// <summary>Of the utterances a person called a repair, the share the system took for an answer (null when there were none).</summary>
    public double? MissedRepairRate => HumanRepairs == 0 ? null : (double)MissedRepairs / HumanRepairs;

    /// <summary>Of the utterances a person called an answer, the share the system took for a repair (null when there were none).</summary>
    public double? AnswerMistakenRate => HumanAnswers == 0 ? null : (double)AnswersTakenForRepairs / HumanAnswers;
}

/// <summary>The audit: groups by exam language and by speaker group, utterances labelled, students the grouping could not place, warnings.</summary>
public sealed record RepairAuditReport(IReadOnlyList<RepairGroupStats> ByLanguage, IReadOnlyList<RepairGroupStats> BySpeaker, int Labelled,
    int Unplaced, IReadOnlyList<string> Warnings)
{
    /// <summary>The total of <see cref="Labelled"/> is not shown while any group is withheld (GAD-T486).</summary>
    public bool TotalWithheld => GroupFairness.WithholdsTotal(ByLanguage.Concat(BySpeaker), g => !g.Reportable);
}

public sealed class RepairRecognitionAudit(GadflyDbContext db, Guid organizationId)
{
    public const string Action = "utterance.repair-labelled";

    /// <summary>The system's call (and the person's label): the utterance was taken as an answer, or as a repair.</summary>
    public const string Answer = "answer", Repair = "repair", Unclear = "unclear";

    /// <summary>Audit entity types: an original answer (keyed by response id) or a student's question to the examiner (keyed by session/turn/exchange).</summary>
    public const string ResponseEntity = nameof(StudentResponse), ExchangeEntity = "StudentExchange";

    /// <summary>The most utterances one draw offers.</summary>
    public const int MaxSample = 50;

    public const string Caveat =
        "A missed repair is an utterance a person heard as a request to repeat, reword or wait, or a question to the examiner, that " +
        "Gadfly took as an answer and graded. An answer taken for a repair was never graded. Rates are over a sample a person labelled, " +
        "spread across what Gadfly decided, the exam language and the student, so compare groups with each other rather than reading " +
        "a rate as Gadfly's overall error rate. Utterances labelled unclear count as labelled but enter neither rate.";

    // ---- Keys -----------------------------------------------------------------------------------------------------------------

    /// <summary>The key of a student's question to the examiner: session id, 0-based turn index and 0-based exchange index.</summary>
    public static string ExchangeKey(Guid sessionId, int turnIndex, int exchangeIndex) => $"{sessionId:D}/{turnIndex}/{exchangeIndex}";

    /// <summary>Reads an exchange key; false for anything else (an original answer's key is its response id).</summary>
    public static bool TryParseExchangeKey(string? key, out Guid sessionId, out int turnIndex, out int exchangeIndex)
    {
        sessionId = default; turnIndex = exchangeIndex = -1;
        var parts = (key ?? "").Split('/');
        return parts.Length == 3 && Guid.TryParse(parts[0], out sessionId)
            && int.TryParse(parts[1], System.Globalization.NumberStyles.None, null, out turnIndex)
            && int.TryParse(parts[2], System.Globalization.NumberStyles.None, null, out exchangeIndex);
    }

    // ---- Labels ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Reads a label as typed or picked: repair, answer or unclear (any case, surrounding space ignored). Empty means withdraw
    /// (<paramref name="label"/> null, returns true); anything else is refused (returns false).
    /// </summary>
    public static bool TryNormalizeLabel(string? input, out string? label)
    {
        label = null;
        var t = input?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(t)) return true;
        if (t is Repair or Answer or Unclear) { label = t; return true; }
        return false;
    }

    /// <summary>The label in an audit event's JSON; null when withdrawn, redacted or unreadable.</summary>
    public static RepairLabel? Parse(string? afterJson)
    {
        if (string.IsNullOrWhiteSpace(afterJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(afterJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("label", out var l) || l.ValueKind != JsonValueKind.String) return null;
            if (!TryNormalizeLabel(l.GetString(), out var label) || label is null) return null;
            var call = doc.RootElement.TryGetProperty("systemCall", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            return new RepairLabel(label, call is Answer or Repair ? call : null, null, default);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The latest label per utterance key in the given sessions, leaving out withdrawn and redacted ones.</summary>
    public static async Task<Dictionary<string, RepairLabel>> LoadAsync(GadflyDbContext db, Guid organizationId, IReadOnlyCollection<Guid> sessionIds,
        CancellationToken ct = default)
    {
        var result = new Dictionary<string, RepairLabel>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in sessionIds.Distinct().Chunk(500))
        {
            var rows = await db.AuditEvents.AsNoTracking()
                .Where(a => a.OrganizationId == organizationId && a.Action == Action && a.SessionId != null && chunk.Contains(a.SessionId.Value)
                    && a.EntityId != null)
                .OrderBy(a => a.Id).Select(a => new { a.EntityId, a.AfterJson, a.ActorUserId, a.At }).ToListAsync(ct);
            foreach (var row in rows)
            {
                if (Parse(row.AfterJson) is { } l) result[row.EntityId!] = l with { By = row.ActorUserId, At = row.At };
                else result.Remove(row.EntityId!);   // withdrawn, or redacted by retention or erasure
            }
        }
        return result;
    }

    // ---- Sampling -------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Draws up to <paramref name="size"/> unlabelled utterances, spread round robin across strata of the system's call and the exam
    /// language (so the rarer repairs and languages are not crowded out by answers in English), and within a stratum across students
    /// (a student is picked again only once every other student in the stratum has been). The same <paramref name="seed"/> gives the same draw.
    /// </summary>
    public static IReadOnlyList<string> Sample(IEnumerable<RepairCandidate> candidates, IReadOnlySet<string> labelled, int size, int seed)
    {
        var rng = new Random(seed);
        var strata = candidates.Where(c => !labelled.Contains(c.Key))
            .GroupBy(c => (c.SystemCall, Language: c.Language.ToLowerInvariant()))
            .OrderBy(g => g.Key.SystemCall, StringComparer.Ordinal).ThenBy(g => g.Key.Language, StringComparer.Ordinal)
            .Select(g => new Queue<RepairCandidate>(SpreadByStudent(g.OrderBy(c => c.Key, StringComparer.Ordinal).OrderBy(_ => rng.Next()).ToList())))
            .ToList();
        var picked = new List<string>();
        while (picked.Count < size && strata.Any(s => s.Count > 0))
            foreach (var stratum in strata.Where(s => s.Count > 0))
            {
                if (picked.Count >= size) break;
                picked.Add(stratum.Dequeue().Key);
            }
        return picked;
    }

    /// <summary>Reorders a shuffled stratum so each student's first utterance comes before anyone's second.</summary>
    private static IEnumerable<RepairCandidate> SpreadByStudent(IReadOnlyList<RepairCandidate> shuffled) =>
        shuffled.GroupBy(c => c.Student).SelectMany(g => g.Select((c, i) => (c, i))).OrderBy(x => x.i).Select(x => x.c);

    // ---- Rate maths -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// One group's counts and rates over its labelled utterances: missed repairs (a person said repair, the system answer) over
    /// the person's repairs, and answers taken for repairs (a person said answer, the system repair) over the person's answers.
    /// Unclear labels count as labelled only. The group is reportable with <see cref="SpeechAccuracy.MinStudentsPerGroup"/> or
    /// more students; otherwise it keeps only its name and size.
    /// </summary>
    public static RepairGroupStats Summarize(string group, IEnumerable<RepairObservation> observations)
    {
        var list = observations.ToList();
        var students = list.Select(o => o.Student).Distinct().Count();
        if (students < SpeechAccuracy.MinStudentsPerGroup) return new RepairGroupStats(group, students, 0, 0, 0, 0, 0, 0, false);
        var repairs = list.Where(o => o.Label == Repair).ToList();
        var answers = list.Where(o => o.Label == Answer).ToList();
        return new RepairGroupStats(group, students, list.Count, list.Count(o => o.Label == Unclear),
            repairs.Count, repairs.Count(o => o.SystemCall == Answer), answers.Count, answers.Count(o => o.SystemCall == Repair), true);
    }

    /// <summary>Too little to compare, or rates that differ by more than <see cref="SpeechRecognitionAudit.DisparityRatio"/> between groups.</summary>
    public static IReadOnlyList<string> Warnings(string grouping, IReadOnlyList<RepairGroupStats> groups)
    {
        var usable = groups.Where(g => g.Reportable && g.Labelled > 0).ToList();
        var w = new List<string>();
        if (usable.Count < 2)
        {
            w.Add($"By {grouping}: fewer than two groups have {SpeechAccuracy.MinStudentsPerGroup} or more students with labelled utterances, so the groups can't be compared yet.");
            return w;
        }
        void Check(string what, Func<RepairGroupStats, double?> rate, string advice)
        {
            var rates = usable.Where(g => rate(g) is not null).Select(g => (g.Group, Rate: rate(g)!.Value)).ToList();
            if (rates.Count < 2) return;
            var hi = rates.MaxBy(r => r.Rate);
            var lo = rates.MinBy(r => r.Rate);
            if (hi.Rate <= 0) return;
            if (lo.Rate <= 0 || hi.Rate / lo.Rate > SpeechRecognitionAudit.DisparityRatio)
                w.Add($"By {grouping}: {what} differs between groups: {hi.Group} {hi.Rate:0.0%} against {lo.Group} {lo.Rate:0.0%}. {advice}");
        }
        Check("the missed-repair rate", g => g.MissedRepairRate,
            "Read the graded answers of the higher group for requests to repeat or reword that were scored as content.");
        Check("the share of answers taken for repairs", g => g.AnswerMistakenRate,
            "Answers taken for repairs were never graded: check the higher group's attempts for answers the examiner handed back.");
        return w;
    }

    // ---- Data -----------------------------------------------------------------------------------------------------------------

    private sealed record SessionRow(Guid Id, Guid StudentUserId, string Language, string? TranscriptJson, DateTimeOffset? RedactedAt);

    /// <summary>Every student utterance in the scope with the system's call, its words and the question it followed.</summary>
    private async Task<List<RepairUtterance>> UtterancesAsync(IReadOnlyCollection<Guid> examIds, CancellationToken ct)
    {
        var sessions = await db.ExamSessions.AsNoTracking()
            .Where(s => s.OrganizationId == organizationId && examIds.Contains(s.ExamId) && s.RedactedAt == null)
            .Select(s => new SessionRow(s.Id, s.StudentUserId, s.Language, s.TranscriptJson, s.RedactedAt)).ToListAsync(ct);
        var byId = sessions.ToDictionary(s => s.Id);
        var result = new List<RepairUtterance>();

        // Answers: original responses (the system took the utterance as an answer).
        foreach (var chunk in sessions.Select(s => s.Id).Chunk(500))
        {
            var responses = await db.StudentResponses.AsNoTracking()
                .Where(r => r.OrganizationId == organizationId && chunk.Contains(r.SessionId) && r.Kind == ResponseKind.Original)
                .Select(r => new { r.Id, r.SessionId, r.TurnId, r.OriginalText, r.SpeechRecognitionText }).ToListAsync(ct);
            var turnIds = responses.Select(r => r.TurnId).Distinct().ToList();
            var turns = new Dictionary<Guid, (int Index, string Question)>();
            foreach (var tchunk in turnIds.Chunk(1000))
                foreach (var t in await db.SessionTurns.AsNoTracking().Where(t => t.OrganizationId == organizationId && tchunk.Contains(t.Id))
                             .Select(t => new { t.Id, t.Index, t.Question }).ToListAsync(ct))
                    turns[t.Id] = (t.Index, t.Question);
            foreach (var r in responses)
            {
                var said = r.SpeechRecognitionText ?? r.OriginalText;
                if (string.IsNullOrWhiteSpace(said) || r.OriginalText.StartsWith("[redacted", StringComparison.Ordinal)) continue;
                var s = byId[r.SessionId];
                var turn = turns.TryGetValue(r.TurnId, out var found) ? found : (Index: -1, Question: "");
                result.Add(new RepairUtterance(r.Id.ToString("D"), s.Id, s.StudentUserId, s.Language, Answer, turn.Index, null, turn.Question, said, null));
            }
        }

        // Repairs: what the student asked the examiner instead of answering (Turn.StudentQuestions). Rewordings asked for with the
        // button (Turn.Rephrasings) are not utterances and are left out.
        foreach (var s in sessions)
        {
            if (string.IsNullOrWhiteSpace(s.TranscriptJson)) continue;
            SocraticSession saved;
            try { saved = SessionTranscriptSerializer.Deserialize(s.TranscriptJson); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or ArgumentException) { continue; }
            foreach (var t in saved.Turns)
                for (var i = 0; i < t.StudentQuestions.Count; i++)
                {
                    var asked = t.StudentQuestions[i].Asked;
                    if (string.IsNullOrWhiteSpace(asked)) continue;
                    result.Add(new RepairUtterance(ExchangeKey(s.Id, t.Index, i), s.Id, s.StudentUserId, s.Language, Repair, t.Index, i, t.Question, asked, null));
                }
        }
        return result;
    }

    /// <summary>How many utterances the scope has, and how many are labelled.</summary>
    public async Task<(int Utterances, int Labelled)> CountsAsync(IReadOnlyCollection<Guid> examIds, CancellationToken ct = default)
    {
        var all = await UtterancesAsync(examIds, ct);
        var labels = await LoadAsync(db, organizationId, all.Select(u => u.SessionId).ToList(), ct);
        return (all.Count, all.Count(u => labels.ContainsKey(u.Key)));
    }

    /// <summary>A fresh seeded draw of unlabelled utterances (at most <see cref="MaxSample"/>), in draw order.</summary>
    public async Task<IReadOnlyList<RepairUtterance>> DrawAsync(IReadOnlyCollection<Guid> examIds, int size, int seed, CancellationToken ct = default)
    {
        var all = await UtterancesAsync(examIds, ct);
        var labels = await LoadAsync(db, organizationId, all.Select(u => u.SessionId).ToList(), ct);
        var labelled = all.Where(u => labels.ContainsKey(u.Key)).Select(u => u.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var keys = Sample(all.Select(u => new RepairCandidate(u.Key, u.Student, u.SystemCall, u.Language)), labelled, Math.Clamp(size, 1, MaxSample), seed);
        var byKey = all.ToDictionary(u => u.Key, StringComparer.OrdinalIgnoreCase);
        return keys.Select(k => byKey[k]).ToList();
    }

    /// <summary>The labelled utterances of the scope, newest label first, for checking or changing.</summary>
    public async Task<IReadOnlyList<RepairUtterance>> DoneAsync(IReadOnlyCollection<Guid> examIds, CancellationToken ct = default)
    {
        var all = await UtterancesAsync(examIds, ct);
        var labels = await LoadAsync(db, organizationId, all.Select(u => u.SessionId).ToList(), ct);
        return all.Where(u => labels.ContainsKey(u.Key)).Select(u => u with { Existing = labels[u.Key] })
            .OrderByDescending(u => u.Existing!.At).ToList();
    }

    /// <summary>
    /// Records (or, with an empty <paramref name="label"/>, withdraws) a person's label for one utterance of this organization.
    /// Returns an error to show, or null when saved.
    /// </summary>
    public async Task<string?> SaveAsync(string key, string? label, Guid actorUserId, string? actorRole, DateTimeOffset now, CancellationToken ct = default)
    {
        if (!TryNormalizeLabel(label, out var clean)) return "Label the utterance repair, answer or unclear.";
        Guid sessionId;
        string entityType, entityId, systemCall;
        if (Guid.TryParse(key, out var responseId))
        {
            var response = await db.StudentResponses.AsNoTracking()
                .Where(r => r.OrganizationId == organizationId && r.Id == responseId && r.Kind == ResponseKind.Original)
                .Select(r => new { r.Id, r.SessionId }).FirstOrDefaultAsync(ct);
            if (response is null) return "That utterance is not an answer in this organization.";
            (sessionId, entityType, entityId, systemCall) = (response.SessionId, ResponseEntity, response.Id.ToString("D"), Answer);
        }
        else if (TryParseExchangeKey(key, out var sid, out var turnIndex, out var exchangeIndex))
        {
            var session = await db.ExamSessions.AsNoTracking().Where(s => s.OrganizationId == organizationId && s.Id == sid)
                .Select(s => new { s.TranscriptJson, s.RedactedAt }).FirstOrDefaultAsync(ct);
            if (session is null || session.RedactedAt is not null || !ExchangeExists(session.TranscriptJson, turnIndex, exchangeIndex))
                return "That utterance is not a question to the examiner in this organization.";
            (sessionId, entityType, entityId, systemCall) = (sid, ExchangeEntity, ExchangeKey(sid, turnIndex, exchangeIndex), Repair);
        }
        else return "That utterance is not one this audit knows.";

        var json = clean is null
            ? JsonSerializer.Serialize(new { withdrawn = true })
            : JsonSerializer.Serialize(new { label = clean, systemCall });
        db.AuditEvents.Add(new AuditEvent
        {
            OrganizationId = organizationId,
            ActorUserId = actorUserId,
            ActorRole = actorRole is { Length: > 40 } r ? r[..40] : actorRole,
            Action = Action,
            EntityType = entityType,
            EntityId = entityId,
            SessionId = sessionId,
            AfterJson = json,
            Reason = clean is null ? "Repair-recognition label withdrawn." : "Repair-recognition label for the repair-recognition audit.",
            At = now,
        });
        await db.SaveChangesAsync(ct);
        return null;
    }

    private static bool ExchangeExists(string? transcriptJson, int turnIndex, int exchangeIndex)
    {
        if (string.IsNullOrWhiteSpace(transcriptJson)) return false;
        try
        {
            var saved = SessionTranscriptSerializer.Deserialize(transcriptJson);
            return turnIndex >= 0 && turnIndex < saved.Turns.Count && exchangeIndex >= 0 && exchangeIndex < saved.Turns[turnIndex].StudentQuestions.Count
                && !string.IsNullOrWhiteSpace(saved.Turns[turnIndex].StudentQuestions[exchangeIndex].Asked);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException or ArgumentException) { return false; }
    }

    // ---- Report ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The audit over the labelled utterances of the given exams, by exam language and by speaker group. <paramref name="groupOf"/>
    /// maps a student to a group (null leaves them out as unplaced): pass <see cref="SpeechRecognitionAudit.PrimaryLanguageGroupsAsync"/>
    /// or a pasted grouping read by <see cref="SpeechRecognitionAudit.ParseGrouping"/>. Without one, each student is placed by the
    /// fillers and repetitions in everything they said in the scope (<see cref="SpeechAccuracy.DisfluencyBand"/>).
    /// </summary>
    public async Task<RepairAuditReport> BuildAsync(IReadOnlyCollection<Guid> examIds, Func<Guid, string?>? groupOf = null, CancellationToken ct = default)
    {
        var all = await UtterancesAsync(examIds, ct);
        var labels = await LoadAsync(db, organizationId, all.Select(u => u.SessionId).ToList(), ct);
        var labelled = all.Where(u => labels.ContainsKey(u.Key))
            .Select(u => (u.Student, u.Language, Obs: new RepairObservation(u.Student, u.SystemCall, labels[u.Key].Label))).ToList();
        return Report(labelled, groupOf ?? DisfluencyGroups(all));
    }

    /// <summary>The report from labelled observations (pure): language groups, speaker groups, unplaced students, warnings.</summary>
    public static RepairAuditReport Report(IReadOnlyList<(Guid Student, string Language, RepairObservation Obs)> labelled, Func<Guid, string?> groupOf)
    {
        var byLanguage = labelled.GroupBy(l => ExamLanguage.EnglishName(l.Language), StringComparer.OrdinalIgnoreCase)
            .Select(g => Summarize("Exam language: " + g.Key, g.Select(l => l.Obs)))
            .OrderBy(g => g.Group, StringComparer.OrdinalIgnoreCase).ToList();
        var placed = labelled.Select(l => (l.Student, l.Obs, Group: CleanGroup(groupOf(l.Student)))).ToList();
        var unplaced = placed.Where(p => p.Group is null).Select(p => p.Student).Distinct().Count();
        var bySpeaker = placed.Where(p => p.Group is not null).GroupBy(p => p.Group!, StringComparer.OrdinalIgnoreCase)
            .Select(g => Summarize(g.First().Group!, g.Select(p => p.Obs)))
            .OrderBy(g => BandOrder(g.Group)).ThenBy(g => g.Group, StringComparer.OrdinalIgnoreCase).ToList();
        var warnings = Warnings("exam language", byLanguage).Concat(Warnings("speaker group", bySpeaker)).ToList();
        return new RepairAuditReport(byLanguage, bySpeaker, labelled.Count, unplaced, warnings);
    }

    /// <summary>Each student's observed-disfluency band over everything they said in the scope.</summary>
    private static Func<Guid, string?> DisfluencyGroups(IEnumerable<RepairUtterance> utterances)
    {
        var bands = utterances.GroupBy(u => u.Student).ToDictionary(g => g.Key,
            g => SpeechAccuracy.DisfluencyBand(SpeechAccuracy.DisfluencyRate(string.Join(" ", g.Select(u => u.Said)))));
        return id => bands.GetValueOrDefault(id);
    }

    private static int BandOrder(string group) => group switch
    {
        SpeechAccuracy.FluentBand => 0,
        SpeechAccuracy.SomeBand => 1,
        SpeechAccuracy.FrequentBand => 2,
        _ => 3,
    };

    private static string? CleanGroup(string? group)
    {
        if (string.IsNullOrWhiteSpace(group)) return null;
        var g = new string(group.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        return g.Length == 0 ? null : g.Length > 60 ? g[..60] : g;
    }
}
