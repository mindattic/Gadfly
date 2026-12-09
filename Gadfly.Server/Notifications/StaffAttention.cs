using Gadfly.Assessment;
using Gadfly.Server.Data;
using Gadfly.Server.Grading;
using Gadfly.Server.Inbox;
using Microsoft.EntityFrameworkCore;

namespace Gadfly.Server.Notifications;

/// <summary>
/// Tells an exam's staff (the person who created it) that a finished attempt will get no result on its own (GAD-T1085): its
/// responses wait on transcript verification, a human grade is due, it is held for instructor review with the grade ready, or its
/// AI grading failed for good. One inbox message and one email per attempt, however many sweeps see it: the inbox message is
/// the marker (unique per kind, session and recipient). The student is not named (graders may be working blind).
/// </summary>
internal static class StaffAttention
{
    public static async Task<int> NotifyAsync(GadflyDbContext db, DateTimeOffset since, int maxFailedJobs, DateTimeOffset now, CancellationToken ct)
    {
        var waiting = await (from s in db.ExamSessions.AsNoTracking()
                             join g in db.FinalGrades.AsNoTracking() on s.Id equals g.SessionId
                             join e in db.Exams.AsNoTracking() on s.ExamId equals e.Id
                             where s.State == SessionState.Ended && s.EndedAt >= since && s.EndReason != GradingStarter.NotAnAttempt
                                   && e.CreatedByUserId != Guid.Empty
                                   && !db.InboxMessages.Any(m => m.Kind == InboxKinds.GradeNeedsStaff && m.SessionId == s.Id)
                                   && (g.Status == GradeStatus.TranscriptVerificationPending || g.Status == GradeStatus.HumanReviewPending
                                       || g.Status == GradeStatus.Finalized && s.NeedsInstructorReview
                                       || (g.Status == GradeStatus.ExaminationCompleted || g.Status == GradeStatus.AiGradingPending)
                                          && db.Jobs.Count(j => j.Kind == AiGradingJob.JobKind && j.State == JobState.Failed
                                                                && j.PayloadJson.Contains(s.Id.ToString().ToLower())) >= maxFailedJobs)
                             orderby s.EndedAt
                             select new { s.Id, s.OrganizationId, s.Attempt, s.NeedsInstructorReview, s.ReviewReason, g.Status, e.Title, e.CreatedByUserId })
            .Take(20).ToListAsync(ct);

        var told = 0;
        foreach (var w in waiting)
        {
            var reason = w.Status switch
            {
                GradeStatus.TranscriptVerificationPending => "Some of the student's responses need a person to resolve the transcript or its meaning before the attempt can be graded.",
                GradeStatus.HumanReviewPending => "The AI's preliminary grades are recorded; the attempt now needs a human examiner's grade.",
                GradeStatus.Finalized => "The attempt is held for instructor review and its grade is not published until a person decides."
                    + (string.IsNullOrWhiteSpace(w.ReviewReason) ? "" : " Reason: " + w.ReviewReason),
                _ => "AI grading failed repeatedly and has stopped retrying; the attempt has no grade. Retry it from the grading queue once the AI panel is available.",
            };
            var link = $"/grading/{w.Id:D}";
            var orgName = await db.Organizations.AsNoTracking().Where(o => o.Id == w.OrganizationId).Select(o => o.Name).FirstOrDefaultAsync(ct) ?? "your organization";
            var name = await db.AuthUsers.AsNoTracking().Where(u => u.Id == w.CreatedByUserId).Select(u => u.DisplayName ?? u.UserName).FirstOrDefaultAsync(ct) ?? "there";
            db.InboxMessages.Add(new InboxMessage
            {
                OrganizationId = w.OrganizationId, RecipientUserId = w.CreatedByUserId, Kind = InboxKinds.GradeNeedsStaff,
                Title = GradingAudit.Trim($"An attempt at {w.Title} needs you", 200)!, Body = $"Attempt {w.Attempt} of {w.Title}. {reason}",
                LinkUrl = link, SessionId = w.Id, CreatedAt = now,
            });
            await EmailOutbox.StageAsync(db, w.OrganizationId, EmailKinds.GradingNeedsAttention, w.CreatedByUserId,
                new(orgName, name, ExamTitle: w.Title, ActionUrl: link, ActionLabel: "Open the attempt", Reason: reason), now, ct, relatedId: w.Id);
            try
            {
                await db.SaveChangesAsync(ct);
                told++;
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();   // another instance told them first; the unique index kept one
            }
        }
        return told;
    }
}
