using Gadfly.Server.Data;
using Gadfly.Server.Demo;
using Gadfly.Server.Jobs;
using Gadfly.Server.Lti;
using Gadfly.Server.Platform;
using Gadfly.Server.Sessions;
using Gadfly.Server.Sources;
using Gadfly.Server.Tenancy;
using Gadfly.Sources;
using Microsoft.EntityFrameworkCore;
using MindAttic.Authentication.Services;

namespace Gadfly.Server.Tours;

/// <summary>What the tour seeding made, for <c>/tour</c>: the exam is null until the source job has built its concept map.</summary>
public sealed class TourState
{
    public Guid OrganizationId { get; set; }
    public Guid StudentId { get; set; }
    public Guid? ExamId { get; set; }
    public bool Failed { get; set; }
}

/// <summary>
/// The tour's throwaway institution (GAD-T1129): on every start in tour mode the tour's own database (<see cref="TourSettings.Database"/>)
/// is dropped and migrated afresh, then gets an organization, a teacher, a student and one published open exam on the tour topic, built
/// from <see cref="TourSettings.Material"/> by the real source job, as <c>--seed-demo</c> builds its assessments. Passwords are random and
/// never shown: the student is signed in by <c>/tour</c>, and nobody signs in as the teacher.
/// </summary>
public static class TourSeeder
{
    public const string OrganizationName = "Gadfly Tour";
    public const string TeacherName = "tour.teacher";
    public const string StudentName = "tour.student";
    public const string EntryPath = "/tour";

    /// <summary>Drops and recreates the tour database; called before anything else touches it.</summary>
    public static async Task ResetDatabaseAsync(GadflyDbContext db, TourSettings settings, ILogger log)
    {
        var name = db.Database.GetDbConnection().Database;
        if (!string.Equals(name, settings.Database, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Tour mode is connected to \"{name}\", not the tour database \"{settings.Database}\"; nothing was reset.");
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
        log.LogWarning("Tour database {Database} recreated.", name);
    }

    /// <summary>Seeds the people and the source collection now, and the exam once the server's job worker has processed the notes.</summary>
    public static async Task RunAsync(WebApplication app)
    {
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Gadfly.Tour");
        var settings = app.Services.GetRequiredService<TourSettings>();
        var state = app.Services.GetRequiredService<TourState>();
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        var assessment = Assessment(settings);
        var plan = await SeedPeopleAndSourcesAsync(scopes, assessment, app.Environment.ContentRootPath, CancellationToken.None);
        state.OrganizationId = plan.OrganizationId;
        state.StudentId = plan.StudentId;
        app.Lifetime.ApplicationStarted.Register(() => _ = Task.Run(async () =>
        {
            var ct = app.Lifetime.ApplicationStopping;
            try
            {
                var (_, courseId, collectionId, jobId) = plan.Collections[0];
                if (jobId is { } id && !await DemoSeeder.WaitForJobAsync(scopes, id, log, ct)) { state.Failed = true; return; }
                using var scope = scopes.CreateSystemScope();
                var db = scope.ServiceProvider.GetRequiredService<GadflyDbContext>();
                var map = await new SqlConceptMapStore(db, plan.OrganizationId).LoadMapAsync(collectionId.ToString(), ct);
                if (map is null || map.Concepts.Count == 0)
                {
                    log.LogError("Tour exam not created: the notes {Material} gave no concept map.", settings.Material);
                    state.Failed = true;
                    return;
                }
                state.ExamId = await DemoSeeder.CreateAssessmentAsync(db, scope.ServiceProvider.GetRequiredService<TimeProvider>(), plan.OrganizationId,
                    plan.TeacherId, [plan.StudentId], assessment, courseId, collectionId, map, "Tour exam seeded by --tour (GAD-T1129).", ct);
                log.LogWarning("Tour exam ready: {Title}; open {Entry} to start it.", assessment.Title, EntryPath);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                state.Failed = true;
                log.LogError(ex, "Tour seeding failed while creating the exam.");
            }
        }));
    }

    /// <summary>
    /// The tour exam, from the tour's notes. On the default photosynthesis notes it has one objective per idea in them (GAD-T1134), so the
    /// planner cannot close every line with sufficient evidence before <see cref="TourSettings.MaxTurns"/> questions; on other notes, one
    /// objective on the topic.
    /// </summary>
    public static DemoAssessment Assessment(TourSettings s) => new(
        Title: $"Tour: {s.Topic}",
        Course: $"Tour: {s.Topic}",
        Subject: s.Topic,
        Topic: s.Topic,
        Collection: $"Tour notes: {s.Topic}",
        MaterialFile: s.Material,
        Instructions: "Answer in your own words and explain why, not only what. Say \"I don't know\" if you don't.",
        Objectives: string.Equals(s.Material, PhotosynthesisMaterial, StringComparison.OrdinalIgnoreCase)
            ? PhotosynthesisObjectives
            : [new DemoObjective("topic", $"Explain {s.Topic}", $"Explains {s.Topic} accurately in their own words and reasons about it.", s.Topic, 10m)],
        Mode: ExamMode.Text);

    public const string PhotosynthesisMaterial = "photosynthesis.md";

    /// <summary>Six lines of inquiry over the photosynthesis notes: each needs two corroborating answers, so at least twelve questions.</summary>
    public static readonly IReadOnlyList<DemoObjective> PhotosynthesisObjectives =
    [
        new("overall", "Explain what photosynthesis makes and from what",
            "States the inputs and outputs of photosynthesis and where the energy is stored.", "Photosynthesis", 10m),
        new("oxygen-source", "Explain where the released oxygen comes from",
            "Traces the oxygen released to the splitting of water, not to carbon dioxide.", "Photolysis splitting water oxygen", 10m),
        new("chlorophyll", "Explain why leaves look green",
            "Relates the colour of leaves to the wavelengths chlorophyll absorbs and reflects.", "Chlorophyll light absorption", 10m),
        new("light-reactions", "Explain what the light-dependent reactions produce",
            "Explains how absorbed light becomes ATP and NADPH in the thylakoid membranes.", "Light-dependent reactions", 10m),
        new("calvin-cycle", "Explain how the Calvin cycle depends on the light reactions",
            "Explains carbon fixation in the stroma and why the cycle stops soon after dark.", "Calvin cycle", 10m),
        new("limiting-factors", "Reason about the factors that limit the rate",
            "Predicts the effect of raising light, carbon dioxide or temperature when each is or is not limiting.", "Limiting factors", 10m),
    ];

    private static async Task<DemoSeeder.SeedPlan> SeedPeopleAndSourcesAsync(IServiceScopeFactory scopes, DemoAssessment a, string contentRoot,
        CancellationToken ct)
    {
        using var scope = scopes.CreateSystemScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<GadflyDbContext>();
        var directory = sp.GetRequiredService<IOrganizationDirectory>();
        var users = sp.GetRequiredService<IUserAdminService>();
        var clock = sp.GetRequiredService<TimeProvider>();
        var password = DemoSeeder.GeneratePassword();

        var created = await directory.CreateOrganizationAsync(OrganizationName, TeacherName, $"{TeacherName}@tour.gadfly.invalid", password, Guid.Empty, ct);
        if (!created.Ok || created.Id is null) throw new InvalidOperationException("Tour organization not created: " + created.Message);
        var org = created.Id.Value;

        var ids = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var (userName, role) in new[] { (TeacherName, OrgRoles.Owner), (StudentName, OrgRoles.Student) })
        {
            var added = await directory.AddMemberAsync(org, userName, $"{userName}@tour.gadfly.invalid", role, password, ct);
            if (!added.Ok || added.Id is null) throw new InvalidOperationException($"Tour account {userName} not created: {added.Message}");
            ids[userName] = added.Id.Value;
            await users.ResetPasswordAsync(added.Id.Value, password, false, ct);
            await db.AuthUsers.Where(u => u.Id == added.Id.Value).ExecuteUpdateAsync(s => s
                .SetProperty(u => u.MustChangePassword, false)
                .SetProperty(u => u.MustEnrollMfa, false), ct);
        }

        var course = new Course
        {
            OrganizationId = org, Title = a.Course, Subject = a.Subject, CreatedByUserId = ids[TeacherName], CreatedAt = clock.GetUtcNow(),
            Description = "The recorded tour's course. Seeded by --tour.",
        };
        db.Courses.Add(course);
        var collection = new SourceCollection
        {
            OrganizationId = org, CourseId = course.Id, Title = a.Collection, CreatedByUserId = ids[TeacherName],
            CreatedAt = clock.GetUtcNow(), Status = ProcessingStatus.Pending, Description = "Source notes for the tour exam.",
        };
        db.SourceCollections.Add(collection);
        await db.SaveChangesAsync(ct);

        var folder = SourceUploads.FolderFor(org, collection.Id);
        Directory.CreateDirectory(folder);
        File.Copy(DemoSeeder.MaterialPath(contentRoot, a.MaterialFile), Path.Combine(folder, a.MaterialFile), overwrite: true);
        var jobId = await sp.GetRequiredService<JobQueue>().EnqueueAsync(SourceProcessingJob.JobKind,
            new SourceProcessingRequest(org, collection.Id, ids[TeacherName], collection.Title, folder), org, ct: ct);

        return new DemoSeeder.SeedPlan(org, ids[TeacherName], ids[StudentName], [(a, course.Id, collection.Id, jobId)]);
    }

    /// <summary>In tour mode the site's root opens the tour, so whoever records it only has to open the site.</summary>
    public static void UseTourRoot(this WebApplication app) =>
        app.Use((context, next) =>
        {
            if (IsRootRequest(context.Request.Method, context.Request.Path))
            {
                context.Response.Redirect(EntryPath);
                return Task.CompletedTask;
            }
            return next(context);
        });

    public static bool IsRootRequest(string method, PathString path) =>
        (HttpMethods.IsGet(method) || HttpMethods.IsHead(method)) && (!path.HasValue || path.Value == "/");

    /// <summary>
    /// <c>/tour</c>, mapped only in tour mode: signs the tour student in and starts (or resumes) their attempt at the tour exam, landing in
    /// the exam room. Until the exam exists it answers 503 with Retry-After, and the page refreshes itself.
    /// </summary>
    public static void MapTourEntry(this WebApplication app)
    {
        app.MapGet(EntryPath, async (HttpContext http, TourState state, GadflyDbContext db, SessionOrchestrator sessions, TimeProvider clock,
            CancellationToken ct) =>
        {
            if (state.Failed) return Results.Problem("The tour exam could not be prepared; see the server log.", statusCode: 500);
            if (state.ExamId is not { } examId)
            {
                http.Response.Headers.RetryAfter = "3";
                return Results.Content("<!DOCTYPE html><meta http-equiv=\"refresh\" content=\"3\"><title>Gadfly tour</title><p>Preparing the tour exam…</p>",
                    "text/html", statusCode: 503);
            }
            await LtiSignIn.SignInAsync(http, db, state.StudentId, state.OrganizationId, clock, ct, amr: "tour");
            try
            {
                var sessionId = await sessions.CreateOrResumeForExamAsync(state.OrganizationId, examId, state.StudentId,
                    http.Request.Headers.UserAgent.ToString(), null, ct);
                return Results.Redirect($"/exam/{sessionId}");
            }
            catch (SessionRefusedException ex)
            {
                return Results.Problem("The tour exam refused to start: " + ex.Message, statusCode: 409);
            }
        }).AllowAnonymous();
    }
}
