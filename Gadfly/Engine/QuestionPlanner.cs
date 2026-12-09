using System.Globalization;
using Gadfly.Assessment;

namespace Gadfly.Engine;

/// <summary>A concept the planner can examine, with the concepts it relates to (for Synthesize moves).</summary>
public sealed record PlannerConcept(string Id, IReadOnlyList<string>? RelatedConceptIds = null);

/// <summary>A pair of the student's own claims that conflict, found by the claim ledger.</summary>
public sealed record ContradictionCandidate(string ConceptId, string FirstClaimId, string SecondClaimId)
{
    /// <summary>
    /// The turn at which the student withdrew one of the two claims (GAD-T441); null while both stand. A withdrawn contradiction
    /// is never put to the student: the withdrawal settled it, and the withdrawn claim is no longer a premise.
    /// </summary>
    public int? WithdrawnAtTurn { get; init; }
}

/// <summary>
/// Where a concept stands in the session. Settled means its evidence is sufficient, at Conceptual Understanding
/// (Level 3) or above, or below it; Inconclusive means its limits were hit first (Insufficient Evidence).
/// "Aporia" is reserved for the student's honest "I don't know", never a settled level.
/// </summary>
public enum ConceptStatus { NotStarted, Open, SettledConceptualOrAbove, SettledBelowConceptual, Inconclusive }

/// <summary>Stored <see cref="ConceptStatus"/> names, including the older ones still in existing rows.</summary>
public static class ConceptStatusNames
{
    /// <summary>The status a stored name stands for: Mastered, Aporia and Exhausted read as their renamed values.</summary>
    public static ConceptStatus? Parse(string? stored) => stored switch
    {
        "Mastered" => ConceptStatus.SettledConceptualOrAbove,
        "Aporia" => ConceptStatus.SettledBelowConceptual,
        "Exhausted" => ConceptStatus.Inconclusive,
        _ => Enum.TryParse<ConceptStatus>(stored, out var s) && Enum.IsDefined(s) ? s : null,
    };

    /// <summary>The name a session report shows, e.g. "settled-below-conceptual".</summary>
    public static string ReportName(ConceptStatus status) => status switch
    {
        ConceptStatus.NotStarted => "not-started",
        ConceptStatus.SettledConceptualOrAbove => "settled-conceptual-or-above",
        ConceptStatus.SettledBelowConceptual => "settled-below-conceptual",
        ConceptStatus.Inconclusive => "insufficient-evidence",
        _ => "open",
    };
}

/// <summary>The planner's decision: the next move, or the end of the session.</summary>
public sealed record PlanDecision
{
    public EndReason End { get; init; } = EndReason.None;
    /// <summary>The concept the question is grounded in.</summary>
    public string? ConceptId { get; init; }
    /// <summary>The learning objective the question examines (GAD-T89).</summary>
    public string? ObjectiveKey { get; init; }
    public MoveKind Move { get; init; }
    public IReadOnlyList<string> TargetClaimIds { get; init; } = [];
    /// <summary>Second concept for a Synthesize move.</summary>
    public string? RelatedConceptId { get; init; }
    /// <summary>This question replaces one that revealed the answer (GAD-T92).</summary>
    public bool IsReplacement { get; init; }
    /// <summary>Why the planner chose this, for the audit trail and the question generator.</summary>
    public string Reason { get; init; } = "";
    public bool EndsSession => End != EndReason.None;

    public static PlanDecision Ending(EndReason reason, string why) => new() { End = reason, Reason = why };
}

/// <summary>
/// The examination control engine (GAD-T89, Component G) and question selection (GAD-T90, Part 2.4). It
/// examines learning objectives one at a time; for the current objective it keeps competing hypotheses about
/// the student's level (the corroborated level, the tentative top, the plausible ceiling) and picks the
/// questioning strategy whose answer best tells them apart, avoiding repetition and respecting difficulty and
/// remaining time. An objective closes when its evidence is sufficient (corroborated, consistent, ceiling
/// tested), when the student reaches aporia a second time (GAD-T1082), or, as a safety net only, when its limits are
/// hit, in which case it is reported as Level 0, Insufficient Evidence. The session's end reason tells a natural
/// ending (Mastery, Aporia, EvidenceComplete) from a cutoff (TurnLimit).
/// Deterministic: the same session, contradictions and time always give the same decision, so a session can
/// be replayed for audit.
/// </summary>
public sealed class QuestionPlanner
{
    /// <summary>Below this score (with no panel analysis) an answer is treated as unclear enough to ask for clarification first.</summary>
    public const double ClarifyBelow = 0.35;
    /// <summary>At or above this score an answer is strong: uncertainties about it are not worth a clarification.</summary>
    public const double PushAbove = 0.7;
    /// <summary>
    /// The fewest questions an open objective gets before the planner may leave it for an unstarted one (GAD-T959): with fewer,
    /// every objective got an opening and a single follow-up, which students heard as a questionnaire. When time cannot give
    /// every objective this depth, fewer objectives are examined and the rest are reported without evidence.
    /// </summary>
    public const int MinThreadDepth = 3;
    /// <summary>How much an untested claim in the last answer favours a move that cross-examines it (GAD-T1083).</summary>
    public const double UntestedClaimBonus = 0.4;
    /// <summary>Assumed seconds per turn before any turn has been timed.</summary>
    public static readonly TimeSpan DefaultTurnDuration = TimeSpan.FromSeconds(90);

    private readonly IReadOnlyList<PlannerConcept> _concepts;
    private readonly Dictionary<string, PlannerConcept> _byId;

    public QuestionPlanner(IReadOnlyList<PlannerConcept> concepts)
    {
        if (concepts.Count == 0) throw new ArgumentException("The planner needs at least one concept.", nameof(concepts));
        if (concepts.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count() != concepts.Count)
            throw new ArgumentException("Concept ids must be unique.", nameof(concepts));
        _concepts = concepts;
        _byId = concepts.ToDictionary(c => c.Id, StringComparer.Ordinal);
    }

    /// <summary>
    /// The status of <paramref name="conceptId"/> in <paramref name="session"/>, derived from the objective it
    /// grounds: Sufficient at Level 3+ reads as SettledConceptualOrAbove, Sufficient below as SettledBelowConceptual,
    /// Inconclusive as Inconclusive.
    /// </summary>
    public static ConceptStatus StatusOf(SocraticSession session, string conceptId)
    {
        var objectives = ExamObjectives.Resolve(session.Policy, [conceptId]);
        var mine = objectives.Where(o => o.ConceptKeys.Contains(conceptId, StringComparer.Ordinal) || o.Key == conceptId).ToList();
        if (mine.Count == 0) return ConceptStatus.NotStarted;
        var statuses = mine.Select(o => ObjectiveAssessor.Assess(session, o)).ToList();
        if (statuses.All(a => a.Status == ObjectiveStatus.NotStarted)) return ConceptStatus.NotStarted;
        if (statuses.Any(a => a.Status is ObjectiveStatus.Open or ObjectiveStatus.NotStarted)) return ConceptStatus.Open;
        if (statuses.Any(a => a.Status == ObjectiveStatus.Inconclusive)) return ConceptStatus.Inconclusive;
        return statuses.All(a => a.Level >= MasteryLevel.ConceptualUnderstanding)
            ? ConceptStatus.SettledConceptualOrAbove : ConceptStatus.SettledBelowConceptual;
    }

    /// <summary>The objectives this planner examines in <paramref name="session"/> (validated against its concepts).</summary>
    public IReadOnlyList<ExamObjective> ObjectivesFor(SocraticSession session)
    {
        var p = session.Policy;
        if (p.Objectives.Count == 0)
        {
            var unknown = p.ConceptIds.Where(id => !_byId.ContainsKey(id)).ToList();
            if (unknown.Count > 0) throw new InvalidOperationException($"The policy names unknown concepts: {string.Join(", ", unknown)}.");
            return ExamObjectives.Resolve(p, _concepts.Select(c => c.Id));
        }
        foreach (var o in p.Objectives)
        {
            if (o.ConceptKeys.Count == 0)
                throw new InvalidOperationException($"Objective '{o.Key}' is grounded in no concept; resolve its concepts before starting.");
            var unknown = o.ConceptKeys.Where(k => !_byId.ContainsKey(k)).ToList();
            if (unknown.Count > 0)
                throw new InvalidOperationException($"Objective '{o.Key}' names unknown concepts: {string.Join(", ", unknown)}.");
        }
        return p.Objectives;
    }

    /// <summary>The assessment of every objective right now.</summary>
    public IReadOnlyList<ObjectiveAssessment> Assess(SocraticSession session, IReadOnlyList<ContradictionCandidate>? contradictions = null) =>
        ObjectiveAssessor.AssessAll(session, ObjectivesFor(session), contradictions);

    /// <summary>Decides the next move.</summary>
    public PlanDecision Next(SocraticSession session, DateTimeOffset now, IReadOnlyList<ContradictionCandidate>? contradictions = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.IsEnded) return PlanDecision.Ending(session.EndReason, "The session has already ended.");
        if (session.OpenTurn is not null || session.AwaitingJudgment is not null)
            throw new InvalidOperationException("Answer and judge the last turn before planning the next one.");

        // No clock ends an exam (GAD-T975): it ends when the conversation reaches its natural conclusion, every objective closed.
        var p = session.Policy;
        var objectives = ObjectivesFor(session);
        var assessments = objectives.ToDictionary(o => o.Key, o => ObjectiveAssessor.Assess(session, o, contradictions), StringComparer.Ordinal);
        var notStarted = objectives.Count(o => assessments[o.Key].Status == ObjectiveStatus.NotStarted);
        var capacity = Capacity(session);
        var current = session.Turns.Count > 0 ? ExamObjectives.KeyOf(session.Turns[^1]) : null;
        var currentOpen = current is not null && assessments.TryGetValue(current, out var a) && a.Status == ObjectiveStatus.Open;
        var turnsOnCurrent = currentOpen ? ObjectiveAssessor.TurnsOn(session, current!).Count : 0;
        // The minimum depth is the policy's own (GAD-T1105): a depth-versus-width study arm may change it; otherwise MinThreadDepth.
        var depth = Math.Max(1, p.MinThreadDepth);

        // The question limit is a backstop, reached only at a topic's end, never mid-line of questioning (GAD-T975): the
        // objective in progress gets to its own natural stopping point, MinThreadDepth questions (GAD-T959), before the
        // backstop closes it. Past that depth the backstop always ends the session (GAD-T1011): it cannot wait on
        // MaxTurnsPerConcept, which may be configured well above MaxTurns and let the overrun run unbounded. That grace is
        // only for the line of questioning that has run since turn one (every turn so far is on it, GAD-T1022): once a
        // later objective has taken its own turn at the podium, the limit it already used up does not come back for the
        // next one, so the backstop ends outright rather than pushing the session past MaxTurns a second time.
        if (session.Turns.Count >= p.MaxTurns)
            return currentOpen && turnsOnCurrent < depth && turnsOnCurrent == session.Turns.Count
                ? FollowUp(session, objectives.First(o => o.Key == current), assessments[current!], contradictions)
                : PlanDecision.Ending(EndReason.TurnLimit, "The question limit is reached at the end of a topic.");

        // A first honest "I don't know" always gets its one return to the student's last standing claim (GAD-T1082), even when a
        // weak answer before it already counts as sufficient evidence of a low level: aporia is reached by being asked again, not
        // by the first admission. Only within the minimum depth, so it can never extend a line past MinThreadDepth.
        if (current is not null && capacity > 0 && session.Turns[^1].Judgment is { } lastJudgment && ObjectiveAssessor.IsAporia(lastJudgment)
            && assessments[current].Answers.Count(x => x.Aporia) == 1 && ObjectiveAssessor.TurnsOn(session, current).Count < depth)
            return FollowUp(session, objectives.First(o => o.Key == current), assessments[current], contradictions);

        // Stay on the objective in progress until its evidence is sufficient or its limits are hit, and for at least
        // MinThreadDepth questions (GAD-T959); past that, leave every unstarted objective room for a corroborated conclusion.
        // MinThreadDepth never costs an unstarted objective its own room (GAD-T971): when capacity cannot reach the depth
        // AND still leave every unstarted objective its MinCorroboratingAnswers, leaving now wins. With none to protect,
        // that check never applies (GAD-T1020): the backstop at MaxTurns ends it, not this one.
        if (currentOpen && (turnsOnCurrent < depth
                ? notStarted == 0 || capacity - (depth - turnsOnCurrent) >= notStarted * p.MinCorroboratingAnswers
                : notStarted == 0 || capacity > notStarted * p.MinCorroboratingAnswers))
            return FollowUp(session, objectives.First(o => o.Key == current), assessments[current!], contradictions);

        var synth = TrySynthesize(session, objectives, assessments, capacity, notStarted);
        if (synth is not null) return synth;

        var next = objectives.FirstOrDefault(o => assessments[o.Key].Status == ObjectiveStatus.NotStarted);
        if (next is not null)
        {
            var leaving = currentOpen
                ? $" Leaving '{assessments[current!].Title}' inconclusive to keep questions for {notStarted} more objective(s)." : "";
            return new PlanDecision
            {
                ObjectiveKey = next.Key, ConceptId = GroundingConcept(session, next), Move = MoveKind.Elicit,
                Reason = $"Opening objective '{next.Title}': an explanation in the student's own words.{leaving}",
            };
        }

        // The end reason tells a natural ending from a cutoff (GAD-T1082): any line closed by a safety net makes it TurnLimit.
        var closed = objectives.Select(o => assessments[o.Key]).ToList();
        var sufficient = closed.Count(x => x.Status == ObjectiveStatus.Sufficient);
        var cutOff = closed.Count(x => x.CutOff);
        if (cutOff > 0)
            return PlanDecision.Ending(EndReason.TurnLimit,
                $"{cutOff} of {closed.Count} line(s) of inquiry were cut off by a question limit before reaching a conclusion (Level 0, Insufficient Evidence); {sufficient} closed with sufficient evidence.");
        if (closed.All(x => x.ClosedInAporia))
            return PlanDecision.Ending(EndReason.Aporia, "Every line of inquiry closed in aporia: the student said honestly, twice, that they did not know.");
        if (closed.All(x => x is { Status: ObjectiveStatus.Sufficient, Level: >= MasteryLevel.ConceptualUnderstanding }))
            return PlanDecision.Ending(EndReason.Mastery, "Every objective closed with the student's position tested and holding at conceptual understanding or above.");
        return PlanDecision.Ending(EndReason.EvidenceComplete,
            $"Every objective closed: {sufficient} with sufficient evidence, {closed.Count - sufficient} inconclusive (Level 0, Insufficient Evidence).");
    }

    /// <summary>How many more questions the question limit leaves; time no longer counts (GAD-T975).</summary>
    public static int Capacity(SocraticSession session) => Math.Max(0, session.Policy.MaxTurns - session.Turns.Count);

    /// <summary>The objective's concept with the fewest questions so far (in order), so grounding rotates.</summary>
    public static string GroundingConcept(SocraticSession session, ExamObjective objective)
    {
        var keys = objective.ConceptKeys.Count > 0 ? objective.ConceptKeys : [objective.Key];
        return keys.OrderBy(k => session.Turns.Count(t => ExamObjectives.KeyOf(t) == objective.Key && t.ConceptId == k))
            .ThenBy(k => keys.ToList().IndexOf(k)).First();
    }

    private PlanDecision FollowUp(SocraticSession session, ExamObjective o, ObjectiveAssessment a, IReadOnlyList<ContradictionCandidate>? contradictions)
    {
        var p = session.Policy;
        var onObjective = ObjectiveAssessor.TurnsOn(session, o.Key);
        var last = onObjective[^1];
        var lastScore = last.Judgment?.OverallScore ?? 0;
        var lastAporia = last.Judgment is { } lj && ObjectiveAssessor.IsAporia(lj);
        PlanDecision Decide(MoveKind move, string reason, bool replacement = false, IReadOnlyList<string>? targets = null, string? concept = null) => new()
        {
            ObjectiveKey = o.Key, ConceptId = concept ?? GroundingConcept(session, o), Move = move, Reason = reason,
            IsReplacement = replacement, TargetClaimIds = targets ?? [],
        };

        // 1. The elenchus: a contradiction between the student's own claims not yet put to them, never twice running.
        var concepts = new HashSet<string>(o.ConceptKeys.Count > 0 ? o.ConceptKeys : [o.Key], StringComparer.Ordinal);
        // Confronted per claim pair, as the assessor counts it: one turn that targets both claims.
        var confronting = session.Turns.Where(t => t.Move == MoveKind.Contradiction).ToList();
        var pending = last.Move == MoveKind.Contradiction ? null : contradictions?.FirstOrDefault(c => concepts.Contains(c.ConceptId)
            && c.WithdrawnAtTurn is null
            && !confronting.Any(t => t.TargetClaimIds.Contains(c.FirstClaimId) && t.TargetClaimIds.Contains(c.SecondClaimId)));
        if (pending is not null)
            return Decide(MoveKind.Contradiction, "Two of the student's own claims conflict: consistency must be settled before any level is stated.",
                targets: [pending.FirstClaimId, pending.SecondClaimId], concept: pending.ConceptId);

        // 2. A leaked question: what followed it is contaminated, so ask a replacement that needs reasoning the leak did not give.
        var leak = ObjectiveAssessor.FirstLeak(session, o.Key);
        if (leak is not null)
        {
            var (move, value, _) = Best(session, o, a, ObjectiveAssessor.LeakResistantMoves);
            var leaked = session.Turns[leak!.Value];
            return Decide(move, $"Turn {leak + 1}'s question was found to reveal expected points ({leaked.Leak!.Source}: {leaked.Leak.Reason}); " +
                $"answers since are contaminated. Replacement question: {MoveProfiles.Tests(move)} (value {F(value)}).", replacement: true);
        }

        // 3. Learning Mode: after a weak answer or a misconception, a hint, then a guided explanation, then reassessment.
        if (p.Mode == AssessmentMode.Learning && !MoveProfiles.IsAssistance(last.Move) && a.AssistsGiven < HintLadders.MaxAssists(p, o, o.Title))
        {
            var misconception = last.Analysis?.Misconceptions.FirstOrDefault(m => m.ObjectiveKey == o.Key);
            if (lastScore < ObjectiveAssessor.NegativeBelow || misconception is not null)
            {
                var move = a.AssistsGiven == 0 ? MoveKind.Hint : MoveKind.GuidedExplanation;
                var why = misconception is not null ? $"a misconception ({misconception.Text})" : lastAporia ? "an honest \"I don't know\"" : "a weak answer";
                var rung = HintLadders.Rung(o, o.Title, a.AssistsGiven, move);
                return Decide(move, $"Learning Mode: after {why}, {(move == MoveKind.Hint ? "a hint" : "a guided explanation")} from the fixed ladder " +
                    $"(rung {rung.Step} of {rung.Of}{(rung.InstructorWritten ? "" : ", default ladder")}); what follows is assisted evidence.");
            }
        }

        // 3a. Aporia (GAD-T1082): after the first honest "I don't know" on a line, return once to the last thing the student
        // did say on it, in their own terms. A second "I don't know" then closes the line (ObjectiveAssessor).
        if (lastAporia && a.Answers.Count(x => x.Aporia) == 1
            && onObjective.Any(t => t.Index < last.Index && t.Judgment is { } earlier && !ObjectiveAssessor.IsAporia(earlier) && !ObjectiveAssessor.IsUnjudged(earlier)))
            return Decide(MoveKind.Probe, "After an honest \"I don't know\", returning once to the student's last standing claim on this objective; a second closes the line in aporia.");

        // 4. An unclear answer: a neutral clarification (Scenario C), never twice running, at most twice per objective.
        var clarifications = onObjective.Count(t => t.Move == MoveKind.Clarify);
        if (last.Move != MoveKind.Clarify && !lastAporia && clarifications < 2 && !MoveProfiles.IsAssistance(last.Move))
        {
            // Only when the meaning could change the judgment: a clearly wrong answer needs no clarification, nor a strong one.
            if (last.Analysis is { IsValid: true } an && an.Uncertainties.Count > 0 && lastScore >= ObjectiveAssessor.NegativeBelow && lastScore < PushAbove)
                return Decide(MoveKind.Clarify, $"The answer's meaning is uncertain ({an.Uncertainties[0]}); asking a neutral clarification before judging further.");
            // A provisionally judged answer (GAD-T508) has no analysis yet because the panel's is still coming, not because the
            // answer was unclear: without this, every weak answer was asked for clarification under deferred judging (GAD-T515).
            var analysisPending = last.Provisional is { FullScore: null };
            if (!analysisPending && last.Analysis is not { IsValid: true } && lastScore < ClarifyBelow && last.Judgment is { } j && !ObjectiveAssessor.IsUnjudged(j))
                return Decide(MoveKind.Clarify, "The last answer was unclear or off target; asking a neutral clarification.");
        }

        // 5. A possible misconception: test it before anything else (counterexample or assumption testing).
        if (a.UntestedMisconceptions.Count > 0 && last.Move is not (MoveKind.Counterexample or MoveKind.AssumptionTesting))
        {
            var (move, value, _) = Best(session, o, a, [MoveKind.Counterexample, MoveKind.AssumptionTesting]);
            return Decide(move, $"Possible misconception ({a.UntestedMisconceptions[0]}); {move} tests {MoveProfiles.Tests(move)} " +
                $"to tell a held misconception from a slip (value {F(value)}).");
        }

        // 6. The elenchus's agreed premise (GAD-T959), once per objective after two answers: a principle the student's own claims
        // rely on, accepted or rejected in their own words, so their position can be tested against what they themselves hold.
        if (p.Mode != AssessmentMode.Learning && onObjective.Count >= 2 && !lastAporia && last.Move is not (MoveKind.Clarify or MoveKind.Contradiction)
            && !MoveProfiles.IsAssistance(last.Move) && !onObjective.Any(t => t.Move == MoveKind.Premise))
            return Decide(MoveKind.Premise, $"The elenchus: putting to the student a principle their own claims rely on; {MoveProfiles.Tests(MoveKind.Premise)}.");

        // 7. Information value: the strategy that best separates the competing hypotheses about the level.
        var (best, bestValue, why2) = Best(session, o, a, MoveProfiles.Strategies);
        return Decide(best, why2);
    }

    /// <summary>
    /// Scores each candidate move by how well its answer would tell the competing level hypotheses apart, and
    /// returns the best with the reason. Ties go to the earlier move in <paramref name="candidates"/>.
    /// </summary>
    internal static (MoveKind Move, double Value, string Reason) Best(SocraticSession session, ExamObjective o, ObjectiveAssessment a,
        IReadOnlyList<MoveKind> candidates)
    {
        var p = session.Policy;
        var onObjective = ObjectiveAssessor.TurnsOn(session, o.Key);
        var last = onObjective[^1];
        int target;
        string hypothesis;
        var shown = a.CorroboratedLevel;
        var high = a.TentativeHigh;
        var ceiling = a.PlausibleCeiling;
        if (MoveProfiles.IsAssistance(last.Move))
        {
            var failed = onObjective.LastOrDefault(t => t.Index < last.Index && MoveProfiles.ProbedLevel(t.Move) > 0);
            target = Math.Max(2, failed is null ? 3 : MoveProfiles.ProbedLevel(failed.Move));
            hypothesis = $"reassessing level {target} after assistance";
        }
        else if (shown < high)
        {
            target = high >= ceiling ? high : (high + ceiling + 1) / 2;
            hypothesis = high > ceiling ? $"conflicting answers around level {high}: re-testing it"
                : high == ceiling ? $"level {high} was shown once (one answer never establishes it): corroborating it"
                : $"level {high} was shown once, not corroborated (one answer never establishes it); distinguishing level {high} from {ceiling}";
        }
        else if (ceiling > shown)
        {
            target = (shown + 1 + ceiling + 1) / 2;
            hypothesis = shown <= 1 && high <= 1
                ? $"nothing above level 1 shown yet; distinguishing level 2 from {ceiling}"
                : $"level {shown} is corroborated; distinguishing level {shown + 1} from {ceiling}";
        }
        else
        {
            target = Math.Min(5, shown + 1);
            hypothesis = $"level {shown} is corroborated and level {shown + 1} failed once; checking the ceiling again before concluding";
        }

        var evidenced = new HashSet<AssessmentDimension>(onObjective.Where(t => t.Judgment is not null && t.Analysis is not null)
            .SelectMany(t => t.Analysis!.Evidence.Where(e => e.ObjectiveKey == o.Key && e.Polarity != EvidencePolarity.Uncertain).Select(e => e.Dimension)));
        foreach (var t in onObjective.Where(t => t.Judgment is not null))
            foreach (var d in MoveProfiles.Dimensions(t.Move)) evidenced.Add(d);
        var gaps = o.Dimensions.Where(d => !evidenced.Contains(d)).ToHashSet();
        var misconception = a.UntestedMisconceptions.FirstOrDefault();
        // The last answer added a claim nothing has tested yet (GAD-T1083): cross-examining it comes before a new
        // comprehension item. A preference, not a rule: the repeat penalties below still rotate in Apply and the rest.
        var untestedClaim = last.Answer is not null && last.Analysis is { Claims.Count: > 0 } && !MoveProfiles.IsAssistance(last.Move);

        var scored = new List<(MoveKind Move, double Value)>();
        foreach (var m in candidates)
        {
            var level = MoveProfiles.ProbedLevel(m);
            var used = onObjective.Count(t => t.Move == m);
            var v = 1.0 - 0.4 * Math.Abs(level - target);
            v -= 0.35 * used;
            if (m == last.Move) v -= 0.5;
            if (misconception is not null && m is MoveKind.Counterexample or MoveKind.AssumptionTesting) v += 0.6;
            if (MoveProfiles.Dimensions(m).Any(gaps.Contains)) v += 0.15;
            if (untestedClaim && MoveProfiles.Elenctic.Contains(m)) v += UntestedClaimBonus;
            v += (p.Difficulty - 3) * 0.05 * (level - 3);
            scored.Add((m, Math.Round(v, 4)));
        }
        var ordered = scored.Select((s, i) => (s.Move, s.Value, i)).OrderByDescending(x => x.Value).ThenBy(x => x.i).ToList();
        var best = ordered[0];
        var runnerUp = ordered.Count > 1 ? $"; next best {ordered[1].Move} {F(ordered[1].Value)}" : "";
        var because = misconception is not null && best.Move is MoveKind.Counterexample or MoveKind.AssumptionTesting
            ? $"Possible misconception ({misconception}); {best.Move} tests {MoveProfiles.Tests(best.Move)}"
            : $"Hypotheses for '{o.Title}': {hypothesis}. {best.Move} tests {MoveProfiles.Tests(best.Move)} (level {MoveProfiles.ProbedLevel(best.Move)})";
        return (best.Move, best.Value, $"{because} (value {F(best.Value)}{runnerUp}).");
    }

    private static string F(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

    private PlanDecision? TrySynthesize(SocraticSession session, IReadOnlyList<ExamObjective> objectives,
        IReadOnlyDictionary<string, ObjectiveAssessment> assessments, int capacity, int notStarted)
    {
        var p = session.Policy;
        // Never at the cost of an unstarted objective, and never as the last question the limit allows.
        if (capacity < 2 || capacity - 1 < notStarted * p.MinCorroboratingAnswers) return null;
        var done = new HashSet<string>(session.Turns.Where(t => t.Move == MoveKind.Synthesize).Select(ExamObjectives.KeyOf), StringComparer.Ordinal);
        bool Strong(ExamObjective x) => assessments[x.Key] is { Status: ObjectiveStatus.Sufficient, Level: >= MasteryLevel.ConceptualUnderstanding };
        foreach (var o in objectives)
        {
            if (!Strong(o) || done.Contains(o.Key)) continue;
            foreach (var conceptKey in o.ConceptKeys.Count > 0 ? o.ConceptKeys : [o.Key])
            {
                if (!_byId.TryGetValue(conceptKey, out var concept)) continue;
                foreach (var related in concept.RelatedConceptIds ?? [])
                {
                    var partner = objectives.FirstOrDefault(x => x.Key != o.Key && Strong(x) && x.ConceptKeys.Contains(related, StringComparer.Ordinal));
                    // One connection question per pair: the partner's own Synthesize already asked about this link.
                    if (partner is null || done.Contains(partner.Key)) continue;
                    return new PlanDecision
                    {
                        ObjectiveKey = o.Key, ConceptId = conceptKey, RelatedConceptId = related, Move = MoveKind.Synthesize,
                        Reason = $"'{o.Title}' and '{partner.Title}' both show conceptual understanding; testing how the student connects them (synthesis, not transfer: only Apply probes transfer).",
                    };
                }
            }
        }
        return null;
    }
}
