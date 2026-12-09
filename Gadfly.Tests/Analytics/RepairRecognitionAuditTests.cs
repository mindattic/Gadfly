using Gadfly.Server.Analytics;
using Gadfly.Sources.Verification;
using NUnit.Framework;

namespace Gadfly.Tests.Analytics;

/// <summary>
/// Repair-recognition audit (GAD-T1106): the seeded sample spreads across the system's call, the exam language and students and never
/// redraws a labelled utterance; labels are read as typed and as stored (withdrawn and redacted ones are not); the missed-repair and
/// answer-taken-for-repair rates, withholding and disparity warnings. Pure.
/// </summary>
[TestFixture]
public class RepairRecognitionAuditTests
{
    private static List<RepairCandidate> Candidates(string call, string language, int students, int each) =>
        Enumerable.Range(0, students).SelectMany(_ =>
        {
            var id = Guid.NewGuid();
            return Enumerable.Range(0, each).Select(_ => new RepairCandidate(Guid.NewGuid().ToString("D"), id, call, language));
        }).ToList();

    [Test]
    public void The_sample_spreads_across_calls_and_languages()
    {
        var answersEn = Candidates(RepairRecognitionAudit.Answer, "en", 20, 5);
        var repairsEn = Candidates(RepairRecognitionAudit.Repair, "en", 3, 1);
        var answersKo = Candidates(RepairRecognitionAudit.Answer, "ko", 3, 1);
        var picked = RepairRecognitionAudit.Sample(answersEn.Concat(repairsEn).Concat(answersKo), new HashSet<string>(), 12, seed: 3);
        Assert.That(picked, Has.Count.EqualTo(12));
        Assert.That(picked.Count(p => repairsEn.Any(c => c.Key == p)), Is.EqualTo(3), "the small stratum gets an equal turn until it runs out");
        Assert.That(picked.Count(p => answersKo.Any(c => c.Key == p)), Is.EqualTo(3));
    }

    [Test]
    public void The_sample_spreads_across_students_and_skips_labelled()
    {
        var all = Candidates(RepairRecognitionAudit.Answer, "en", 4, 5);
        var labelled = all.Take(3).Select(c => c.Key).ToHashSet();
        var picked = RepairRecognitionAudit.Sample(all, labelled, 4, seed: 11);
        Assert.That(picked, Has.None.Matches<string>(labelled.Contains));
        Assert.That(picked.Select(p => all.Single(c => c.Key == p).Student).Distinct().Count(), Is.EqualTo(4), "one per student before anyone's second");
    }

    [Test]
    public void The_same_seed_gives_the_same_draw_whatever_the_order()
    {
        var all = Candidates(RepairRecognitionAudit.Answer, "en", 6, 3).Concat(Candidates(RepairRecognitionAudit.Repair, "es", 4, 2)).ToList();
        var a = RepairRecognitionAudit.Sample(all, new HashSet<string>(), 8, seed: 42);
        var b = RepairRecognitionAudit.Sample(Enumerable.Reverse(all), new HashSet<string>(), 8, seed: 42);
        Assert.That(b, Is.EqualTo(a));
    }

    [TestCase("repair", true, "repair")]
    [TestCase("  Answer ", true, "answer")]
    [TestCase("UNCLEAR", true, "unclear")]
    [TestCase("", true, null)]
    [TestCase(null, true, null)]
    [TestCase("maybe", false, null)]
    public void Labels_are_read_as_typed(string? input, bool ok, string? expected)
    {
        Assert.That(RepairRecognitionAudit.TryNormalizeLabel(input, out var label), Is.EqualTo(ok));
        Assert.That(label, Is.EqualTo(expected));
    }

    [Test]
    public void Stored_labels_are_read_back_and_withdrawn_or_redacted_ones_are_not()
    {
        var l = RepairRecognitionAudit.Parse("{\"label\":\"repair\",\"systemCall\":\"answer\"}");
        Assert.That(l?.Label, Is.EqualTo("repair"));
        Assert.That(l?.SystemCall, Is.EqualTo("answer"));
        Assert.That(RepairRecognitionAudit.Parse("{\"withdrawn\":true}"), Is.Null);
        Assert.That(RepairRecognitionAudit.Parse(null), Is.Null);
        Assert.That(RepairRecognitionAudit.Parse("{\"label\":\"bogus\"}"), Is.Null);
        Assert.That(RepairRecognitionAudit.Parse("not json"), Is.Null);
    }

    [Test]
    public void Exchange_keys_round_trip()
    {
        var sid = Guid.NewGuid();
        var key = RepairRecognitionAudit.ExchangeKey(sid, 4, 2);
        Assert.That(RepairRecognitionAudit.TryParseExchangeKey(key, out var s, out var t, out var e), Is.True);
        Assert.That((s, t, e), Is.EqualTo((sid, 4, 2)));
        Assert.That(RepairRecognitionAudit.TryParseExchangeKey(sid.ToString(), out _, out _, out _), Is.False);
        Assert.That(key.Length, Is.LessThanOrEqualTo(80), "fits the audit event's entity id");
    }

    private static IEnumerable<RepairObservation> Obs(Guid student, string call, string label, int n) =>
        Enumerable.Range(0, n).Select(_ => new RepairObservation(student, call, label));

    [Test]
    public void Rates_count_missed_repairs_and_answers_taken_for_repairs()
    {
        var students = Enumerable.Range(0, SpeechAccuracy.MinStudentsPerGroup).Select(_ => Guid.NewGuid()).ToList();
        var obs = students.SelectMany(s => Obs(s, RepairRecognitionAudit.Answer, RepairRecognitionAudit.Answer, 3))   // answers, right
            .Concat(Obs(students[0], RepairRecognitionAudit.Answer, RepairRecognitionAudit.Repair, 1))                  // missed repair
            .Concat(Obs(students[1], RepairRecognitionAudit.Repair, RepairRecognitionAudit.Repair, 3))                  // repairs, right
            .Concat(Obs(students[2], RepairRecognitionAudit.Repair, RepairRecognitionAudit.Answer, 1))                  // answer taken for repair
            .Concat(Obs(students[3], RepairRecognitionAudit.Repair, RepairRecognitionAudit.Unclear, 2));                // unclear
        var g = RepairRecognitionAudit.Summarize("All", obs);
        Assert.That(g.Reportable, Is.True);
        Assert.That(g.Labelled, Is.EqualTo(5 * 3 + 1 + 3 + 1 + 2));
        Assert.That(g.Unclear, Is.EqualTo(2));
        Assert.That(g.MissedRepairRate, Is.EqualTo(1.0 / 4));
        Assert.That(g.AnswerMistakenRate, Is.EqualTo(1.0 / 16));
    }

    [Test]
    public void Small_groups_are_withheld_and_empty_denominators_have_no_rate()
    {
        var few = Enumerable.Range(0, SpeechAccuracy.MinStudentsPerGroup - 1)
            .SelectMany(_ => Obs(Guid.NewGuid(), RepairRecognitionAudit.Answer, RepairRecognitionAudit.Repair, 2));
        var g = RepairRecognitionAudit.Summarize("Few", few);
        Assert.That(g.Reportable, Is.False);
        Assert.That(g.Labelled, Is.Zero);
        Assert.That(g.MissedRepairRate, Is.Null);

        var answersOnly = Enumerable.Range(0, SpeechAccuracy.MinStudentsPerGroup)
            .SelectMany(_ => Obs(Guid.NewGuid(), RepairRecognitionAudit.Answer, RepairRecognitionAudit.Answer, 1));
        Assert.That(RepairRecognitionAudit.Summarize("Answers", answersOnly).MissedRepairRate, Is.Null);
    }

    private static RepairGroupStats Group(string name, int repairs, int missed, int answers = 10, int taken = 0) =>
        new(name, SpeechAccuracy.MinStudentsPerGroup, repairs + answers, 0, repairs, missed, answers, taken, true);

    [Test]
    public void A_gap_in_missed_repairs_is_warned()
    {
        var w = RepairRecognitionAudit.Warnings("speaker group", [Group("Fluent", 10, 1), Group("Frequent", 10, 4)]);
        Assert.That(w, Has.Count.EqualTo(1));
        Assert.That(w[0], Does.Contain("missed-repair").And.Contain("Frequent 40.0%"));
    }

    [Test]
    public void Close_rates_raise_no_warning_and_one_group_cannot_be_compared()
    {
        Assert.That(RepairRecognitionAudit.Warnings("speaker group", [Group("A", 10, 4), Group("B", 10, 4)]), Is.Empty);
        var one = RepairRecognitionAudit.Warnings("exam language", [Group("A", 10, 4)]);
        Assert.That(one, Has.Count.EqualTo(1));
        Assert.That(one[0], Does.Contain("can't be compared"));
    }

    [Test]
    public void The_report_groups_by_language_and_speaker_and_counts_unplaced()
    {
        var en = Enumerable.Range(0, SpeechAccuracy.MinStudentsPerGroup).Select(_ => Guid.NewGuid()).ToList();
        var ko = Enumerable.Range(0, 2).Select(_ => Guid.NewGuid()).ToList();
        var labelled = en.Select(s => (s, "en", new RepairObservation(s, RepairRecognitionAudit.Answer, RepairRecognitionAudit.Repair)))
            .Concat(ko.Select(s => (s, "ko", new RepairObservation(s, RepairRecognitionAudit.Repair, RepairRecognitionAudit.Repair)))).ToList();
        var report = RepairRecognitionAudit.Report(labelled, id => en.Contains(id) ? "Group A" : null);
        Assert.That(report.ByLanguage, Has.Count.EqualTo(2));
        Assert.That(report.ByLanguage.Single(g => g.Reportable).MissedRepairRate, Is.EqualTo(1.0));
        Assert.That(report.ByLanguage.Count(g => !g.Reportable), Is.EqualTo(1), "two Korean speakers are too few to report");
        Assert.That(report.TotalWithheld, Is.True);
        Assert.That(report.BySpeaker.Single().Group, Is.EqualTo("Group A"));
        Assert.That(report.Unplaced, Is.EqualTo(2));
    }
}
