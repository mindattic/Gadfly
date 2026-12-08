namespace Gadfly.Server.Data;

// The platform schema (GAD-T40, docs/SOCRATIC_PLATFORM.md "Data"). Every tenant-owned row carries
// OrganizationId (a MindAttic.Authentication organization id); GAD-T42 adds the global query filter
// that scopes every query to the caller's active organization. User ids are MindAttic.Authentication
// AuthUser ids. Rows are never cascade-deleted: retention and data-deletion jobs (GAD-T61) remove
// them explicitly and auditably.

/// <summary>A row that belongs to one customer organization.</summary>
public interface ITenantOwned
{
    Guid OrganizationId { get; set; }
}

// ---------------------------------------------------------------- organizations (library)

// Customer organizations and their members live in MindAttic.Authentication's opt-in organization tables
// (auth.AuthOrganizations, auth.AuthMemberships; GAD-T156, M.AUTH-T34). GadflyDbContext exposes them as
// Organizations and OrganizationMembers; IOrganizationDirectory is the facade over the library's services.
// Not ITenantOwned: a user's memberships span organizations. OrganizationSettings below stays Gadfly's own.

// ---------------------------------------------------------------- organization settings

public sealed class OrganizationSettings
{
    public Guid OrganizationId { get; set; }
    /// <summary>Days audio and transcripts are kept (decision D7 default 90).</summary>
    public int RetentionDays { get; set; } = 90;
    /// <summary>Monthly provider-cost ceiling in USD; null = unlimited.</summary>
    public decimal? MonthlyCostQuotaUsd { get; set; }
    public string? DefaultVoiceId { get; set; }
    public string? DefaultAvatarId { get; set; }
    /// <summary>
    /// GAD-T415, GAD-T616: the examiner's voice quality/speed tier for this organization's voice exams (<see cref="Gadfly.Server.Voice.VoiceTier"/>
    /// id, e.g. "fast", "quality"); an exam's own tier wins. Null: the deployment's model (Gadfly:Voice:TtsModels / TtsModel).
    /// </summary>
    public string? VoiceTier { get; set; }
    /// <summary>
    /// Decision D18 (GAD-T170). True (the default): an Instructor sees and manages only the courses, collections and
    /// assessments they created, and the assignments, sessions, grading and analytics under them; Owner and Admin keep
    /// the whole organization. False restores the earlier behavior where every Instructor sees everything.
    /// </summary>
    public bool InstructorsSeeOnlyOwn { get; set; } = true;
    /// <summary>GAD-T259: the organization is in the EU/EEA or examines students there; voice measurements then default to off.</summary>
    public bool InEuropeanUnion { get; set; }
    /// <summary>GAD-T259: whether voice measurements (VoiceStrain) run in voice exams. See <see cref="VoiceMeasuresSetting"/>.</summary>
    public VoiceMeasuresSetting VoiceMeasures { get; set; } = VoiceMeasuresSetting.RegionDefault;
    /// <summary>
    /// GAD-T285: separation of duties in grading. False (the default): the person who entered a grade's human score cannot
    /// reconcile its disagreements or approve it. True: a small organization with one grader may, and every such act is
    /// audited as grade.separation-of-duties.waived. Turning it on or off is audited too.
    /// </summary>
    public bool AllowSingleGrader { get; set; }
    /// <summary>GAD-T444: whether a grade's approver must be someone other than whoever reconciled it. See <see cref="ApproverSeparationSetting"/>.</summary>
    public ApproverSeparationSetting ApproverSeparation { get; set; } = ApproverSeparationSetting.Automatic;
    // ---- plans, seats and licences (GAD-T309). Numbers mirror Platform/PlanCatalog.cs, which also lists them for the
    // pricing page (GAD-T308); a platform admin may override any of them for one organization (e.g. a Custom plan). ----
    /// <summary>Trial, Standard, Institution or Custom; see <see cref="Gadfly.Server.Platform.PlanCatalog"/>.</summary>
    public string Plan { get; set; } = "Trial";
    /// <summary>Owner/Admin/Instructor/Examiner/SecondReviewer accounts this organization may have active at once.</summary>
    public int StaffSeatLimit { get; set; } = 3;
    /// <summary>Student accounts this organization may have active at once.</summary>
    public int StudentSeatLimit { get; set; } = 25;
    /// <summary>
    /// Exam sessions allowed in the current period: a calendar month for a paid plan, or the Trial's one-off 30 days
    /// (<see cref="TrialStartedAt"/>). Null means no cap (a Custom plan by agreement).
    /// </summary>
    public int? MonthlyExamAllowance { get; set; } = 50;
    /// <summary>When the Trial period started; null once a platform admin moves the organization to a paid plan.</summary>
    public DateTimeOffset? TrialStartedAt { get; set; }
    /// <summary>Trial: when the 30-day trial ends. Paid plans: the renewal date a platform admin set, shown to the owner.</summary>
    public DateTimeOffset? PlanRenewsAt { get; set; }
    /// <summary>A platform admin's freeform note on a Custom plan's agreement (seats, exams, price).</summary>
    public string? PlanNote { get; set; }
    /// <summary>Whether Gadfly's own notification emails (exam assigned, reminders, results, appeals...) send for this organization (GAD-T310). Invitation emails are unaffected.</summary>
    public bool EmailNotificationsEnabled { get; set; } = true;
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A student's own notification choice (GAD-T310): opting out of exam-due reminders. Never affects released results, which stay operationally important.</summary>
public sealed class StudentNotificationPreference : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid UserId { get; set; }
    public bool RemindersOptedOut { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// One message in a user's in-app inbox (GAD-T701), posted by Inbox/InboxService (the grading job's preliminary and final
/// results, GAD-T702). At most one per (Kind, SessionId, RecipientUserId) when SessionId is set, so job retries don't repeat it.
/// </summary>
public sealed class InboxMessage : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid RecipientUserId { get; set; }
    /// <summary>What it is about, dotted: one of Inbox/InboxKinds.cs (grade.preliminary, grade.final).</summary>
    public string Kind { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Plain text; line breaks are kept when shown.</summary>
    public string Body { get; set; } = "";
    /// <summary>An app-relative link to where the message leads (a result page), if any.</summary>
    public string? LinkUrl { get; set; }
    public Guid? SessionId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}

/// <summary>One notification email Gadfly queued or sent (GAD-T310): every send is recorded, whether delivered or not.</summary>
public enum EmailLogStatus { Queued, Sent, Failed, Skipped }

public sealed class EmailLog : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    /// <summary>One of Notifications/EmailKinds.cs (exam-assigned, reminder, result-released, appeal-received, appeal-decided, attempt-reset, test).</summary>
    public string Kind { get; set; } = "";
    public Guid? ToUserId { get; set; }
    public string? ToEmail { get; set; }
    /// <summary>The assignment, session or appeal this email is about, for idempotency and the admin preview's log.</summary>
    public Guid? RelatedId { get; set; }
    public string? Subject { get; set; }
    public EmailLogStatus Status { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
}

/// <summary>
/// GAD-T259: voice measurements in voice exams. RegionDefault (the default): off for an EU/EEA organization and for a student
/// marked as living in the EU/EEA (EU AI Act Art. 5(1)(f)), on elsewhere. Off and On apply to every student.
/// </summary>
public enum VoiceMeasuresSetting { RegionDefault, Off, On }

/// <summary>
/// GAD-T444 (ElenchusAtScale M13, Section 3.8): whether the person who reconciled a grade's disagreement may also approve it.
/// Automatic (the default): not while someone else in the organization could approve it; when no one else can (a two-person
/// team, or "Allow a single grader" is on) it goes ahead and is audited. Always: never. Off: allowed, each time audited.
/// Stored as a number.
/// </summary>
public enum ApproverSeparationSetting { Automatic, Always, Off }

// ---------------------------------------------------------------- source material

public enum ProcessingStatus { Pending, Processing, Ready, Failed }

public sealed class SourceCollection : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    /// <summary>The course whose approved materials these are (master plan Part 14.1).</summary>
    public Guid? CourseId { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public ProcessingStatus Status { get; set; }
    /// <summary>Bumped whenever the concept map or any rubric changes.</summary>
    public int ConceptMapVersion { get; set; }
    public List<SourceDocument> Documents { get; set; } = [];
}

public sealed class SourceDocument : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid CollectionId { get; set; }
    public SourceCollection? Collection { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = "";
    /// <summary>The stored original (MindAttic.Storage uid, or a blob path).</summary>
    public string? StorageRef { get; set; }
    public ProcessingStatus Status { get; set; }
    public string? Error { get; set; }
    public int? PageCount { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public DateTimeOffset? IngestedAt { get; set; }
}

public sealed class SourceChunk : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid CollectionId { get; set; }
    public Guid DocumentId { get; set; }
    public SourceDocument? Document { get; set; }
    public int Ordinal { get; set; }
    public string Text { get; set; } = "";
    /// <summary>Human-readable location: page, chapter, section.</summary>
    public string? Location { get; set; }
    public int TokenCount { get; set; }
    /// <summary>float32 little-endian vector.</summary>
    public byte[]? Embedding { get; set; }
    public string? EmbeddingModel { get; set; }
}

// ---------------------------------------------------------------- concept map and rubric

public sealed class Concept : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid CollectionId { get; set; }
    /// <summary>Stable key that survives re-extraction; sessions refer to concepts by it.</summary>
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Definition { get; set; } = "";
    public string? Summary { get; set; }
    /// <summary>JSON array of strings.</summary>
    public string KeyFactsJson { get; set; } = "[]";
    /// <summary>JSON array of strings: concept-level wrong beliefs (rubrics add their own).</summary>
    public string MisconceptionsJson { get; set; } = "[]";
    public int Ordinal { get; set; }
    public bool EditedByInstructor { get; set; }
    public bool IsArchived { get; set; }
    public List<ConceptCitation> Citations { get; set; } = [];
    public List<RubricPoint> RubricPoints { get; set; } = [];
}

public sealed class ConceptRelation : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid FromConceptId { get; set; }
    public Guid ToConceptId { get; set; }
    /// <summary>e.g. "prerequisite", "part-of", "contrasts-with", "causes".</summary>
    public string Kind { get; set; } = "";
}

public sealed class ConceptCitation : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid ConceptId { get; set; }
    public Guid ChunkId { get; set; }
    public string? Quote { get; set; }
}

public enum RubricPointKind { Understanding, AcceptableVariant, Misconception }

public sealed class RubricPoint : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid ConceptId { get; set; }
    public int RubricVersion { get; set; }
    public RubricPointKind Kind { get; set; }
    public string Text { get; set; } = "";
    public double Weight { get; set; } = 1.0;
    /// <summary>JSON array of { chunkId, quote }.</summary>
    public string CitationsJson { get; set; } = "[]";
    public bool EditedByInstructor { get; set; }
}

// ---------------------------------------------------------------- exams and sessions

public enum ExamStatus { Draft, Published, Archived }
public enum ExamMode { Voice, Text }
public enum IntegrityLevel { Off, Standard, Strict }

/// <summary>GAD-T879: the exam card description's limit (a sentence or two; the column allows some room for other languages).</summary>
public static class ExamDescriptions
{
    public const int MaxLength = 1000;
}

public sealed class Exam : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid CollectionId { get; set; }
    /// <summary>The course this assessment belongs to (master plan Part 12.1).</summary>
    public Guid? CourseId { get; set; }
    public string Subject { get; set; } = "";
    public string Topic { get; set; } = "";
    /// <summary>Examination evaluates; Learning develops (Part 3). Evidence never mixes without a policy rule.</summary>
    public Gadfly.Assessment.AssessmentMode AssessmentMode { get; set; } = Gadfly.Assessment.AssessmentMode.Examination;
    public string Title { get; set; } = "";
    /// <summary>GAD-T879: one or two sentences on what the exam covers, shown on the student's exam card (not spoken).</summary>
    public string? Description { get; set; }
    public string? Instructions { get; set; }
    /// <summary>Serialized Gadfly.Engine.SessionPolicy (concept keys, budget, difficulty...).</summary>
    public string PolicyJson { get; set; } = "{}";
    public ExamMode Mode { get; set; } = ExamMode.Voice;   // every exam is spoken on camera; typing is a per-student accommodation
    public IntegrityLevel IntegrityLevel { get; set; } = IntegrityLevel.Standard;
    public string? VoiceId { get; set; }
    public string? AvatarId { get; set; }
    /// <summary>GAD-T415, GAD-T616: this exam's examiner voice tier (<see cref="Gadfly.Server.Voice.VoiceTier"/> id); null = the organization's, else the deployment's.</summary>
    public string? VoiceTier { get; set; }
    public string PromptSetId { get; set; } = "exam";
    public int PromptSetVersion { get; set; }
    public ExamStatus Status { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    /// <summary>
    /// The languages a student may take this exam in (GAD-T539), comma-separated BCP-47 tags (Gadfly.Engine.ExamLanguage); English,
    /// Korean and Spanish by default (GAD-T611). The source material and rubric stay in their own language; LanguageEntities.cs holds the per-language texts.
    /// </summary>
    public string Languages { get; set; } = Gadfly.Engine.ExamLanguage.DefaultOffered;
    /// <summary>GAD-T656: the organization's category this exam is filed under (<see cref="ExamCategory"/>); null = uncategorized.</summary>
    public Guid? CategoryId { get; set; }
    /// <summary>
    /// GAD-T668: open catalog access. When true (the default) any student in the organization can take this exam without being
    /// assigned, once open exams are on (<c>Gadfly:OpenExams</c>); when false only students an instructor assigned see it.
    /// </summary>
    public bool OpenToAllStudents { get; set; } = true;
}

/// <summary>
/// An organization's exam category (GAD-T656), e.g. "Biology" or "Midterms": a name, a URL-safe slug unique within the
/// organization, a sort order for lists, and optional per-language display names. Exams point at it through
/// <see cref="Exam.CategoryId"/>.
/// </summary>
public sealed class ExamCategory : ITenantOwned
{
    public const int MaxNameLength = 100;
    public const int MaxSlugLength = 100;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    /// <summary>The category's name in English (the default shown when no display name exists for a language).</summary>
    public string Name { get; set; } = "";
    /// <summary>Lower-case letters, digits and hyphens; unique within the organization.</summary>
    public string Slug { get; set; } = "";
    /// <summary>Lists show categories by this, lowest first, then by name.</summary>
    public int SortOrder { get; set; }
    /// <summary>JSON object: BCP-47 primary language tag (lower case, e.g. "ko") to the category's name in that language.</summary>
    public string DisplayNamesJson { get; set; } = "{}";
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ExamAssignment : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid ExamId { get; set; }
    public Exam? Exam { get; set; }
    public Guid StudentUserId { get; set; }
    public DateTimeOffset? OpensAt { get; set; }
    public DateTimeOffset? ClosesAt { get; set; }
    public int AttemptsAllowed { get; set; } = 1;
    public Guid AssignedByUserId { get; set; }
    public DateTimeOffset AssignedAt { get; set; }
    /// <summary>Set when the instructor releases results to the student.</summary>
    public DateTimeOffset? ResultsReleasedAt { get; set; }
    /// <summary>
    /// Accessibility accommodation (extra time): the exam's time budget is multiplied by this for this student
    /// (1 = none, 1.25, 1.5, 2; at most 4). Copied into the session's policy when the attempt starts (GAD-T120).
    /// </summary>
    public decimal TimeMultiplier { get; set; } = 1m;
    /// <summary>
    /// Accommodation (GAD-T261): eye contact is not expected of this student in the voice interview room (for example autism,
    /// low vision, nystagmus or a cultural norm). The screen never fades for looking away and the examiner never asks out loud for
    /// eye contact or remarks on reading-like eyes; the episodes are still noted, marked as accommodated and kept at Info.
    /// </summary>
    public bool GazeAccommodation { get; set; }
    /// <summary>
    /// GAD-T259: the student lives in the EU/EEA. Under the organization's default setting their voice is not measured in voice
    /// exams (EU AI Act Art. 5(1)(f)); nothing else changes.
    /// </summary>
    public bool StudentInEuropeanUnion { get; set; }
    /// <summary>
    /// Accommodation (GAD-T260): this student types their answers instead of speaking them, for a documented speech, hearing or
    /// anxiety need. Granted only by an instructor or admin, for one student on one assignment, and audited; a student can never
    /// switch to typing themselves. The camera, the examiner's spoken questions and the gaze check still run (the gaze check unless
    /// <see cref="GazeAccommodation"/> is also on): only the answer channel changes, and each typed answer is stored as typed.
    /// </summary>
    public bool TypedAnswerAccommodation { get; set; }
    /// <summary>
    /// Accommodation (GAD-T604): leaving the exam window never marks this student's attempts for instructor review (for example
    /// assistive technology or a screen reader that takes focus, or a documented need to step away). Absences are still noted, and
    /// the exam still pauses. Granted only by staff who may assign exams, for one student on one assignment, and audited.
    /// </summary>
    public bool WindowAbsenceFlagOff { get; set; }
    /// <summary>
    /// Accommodation (GAD-T604): a raised count of absences from the exam window that marks the attempt for review (null: the
    /// standard <see cref="Integrity.WindowFocusRecorder.ReviewAfterCount"/>). Never lower than the standard.
    /// </summary>
    public int? WindowAbsenceReviewAfterCount { get; set; }
    /// <summary>
    /// Accommodation (GAD-T604): a raised length, in seconds, of one absence that marks the attempt for review (null: the standard
    /// <see cref="Integrity.WindowFocusRecorder.ReviewAfterLong"/>). Never shorter than the standard.
    /// </summary>
    public int? WindowAbsenceReviewAfterSeconds { get; set; }
}

public enum SessionState { Created, ConsentGiven, Running, Paused, Ended, Failed }

public sealed class ExamSession : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid AssignmentId { get; set; }
    public ExamAssignment? Assignment { get; set; }
    public Guid ExamId { get; set; }
    public Guid StudentUserId { get; set; }
    public int Attempt { get; set; } = 1;
    public SessionState State { get; set; }
    /// <summary>Gadfly.Engine.EndReason name once ended.</summary>
    public string? EndReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    /// <summary>Serialized policy actually used (a snapshot of the exam's at start).</summary>
    public string PolicyJson { get; set; } = "{}";
    public string PromptSetSha256 { get; set; } = "";
    public int ConceptMapVersion { get; set; }
    public DateTimeOffset? ConsentRecordedAt { get; set; }
    /// <summary>SHA-256 of the consent text the student accepted.</summary>
    public string? ConsentTextSha256 { get; set; }
    public string? ClientInfo { get; set; }
    /// <summary>The engine's full session (SessionTranscriptSerializer), saved after every step; the resume point.</summary>
    public string? TranscriptJson { get; set; }
    /// <summary>The claim ledger (ClaimLedger.ToJson), saved with the transcript.</summary>
    public string? LedgerJson { get; set; }
    /// <summary>The concept map and rubrics this session started on (GAD-T72), so later edits can't change how it is judged.</summary>
    public string? SubjectSnapshotJson { get; set; }
    /// <summary>When the retention job removed what the student said (GAD-T61); the outcome is kept.</summary>
    public DateTimeOffset? RedactedAt { get; set; }
    /// <summary>Optimistic-concurrency token: two servers can't both advance one session.</summary>
    public byte[]? RowVersion { get; set; }
    /// <summary>
    /// The language this attempt is conducted in (GAD-T534): a BCP-47 tag (Gadfly.Engine.ExamLanguage), chosen before Begin and fixed
    /// for the attempt. The examiner asks and the student answers in it; the rubric stays in the source language.
    /// </summary>
    public string Language { get; set; } = Gadfly.Engine.ExamLanguage.English;
    /// <summary>
    /// The student's primary language when the attempt started, copied from their StudentLanguageProfile (GAD-T552), so a later edit
    /// of the profile never changes how a finished attempt was conducted. Null when the student had no profile (treated as the exam
    /// language). Used only to switch the non-native-speaker adaptations on (GAD-T555) and to group fairness views (GAD-T549): it is never
    /// shown to graders and never sent to the judges, and it is never inferred from the voice (EU AI Act Art. 5(1)(g)).
    /// </summary>
    public string? PrimaryLanguage { get; set; }
    /// <summary>
    /// The examiner voice the student picked on the get-ready page (GAD-T1035, a <see cref="Gadfly.Server.Voice.VoiceTier"/> id); null = the
    /// exam's, else the organization's, else the deployment's.
    /// </summary>
    public string? VoiceTier { get; set; }
    /// <summary>
    /// A person must look at this attempt before its result stands (GAD-T511: repeated or long absences from the exam window, and any
    /// other reason the system will not decide alone). The results are kept; nothing is cancelled automatically (GDPR Art. 22).
    /// </summary>
    public bool NeedsInstructorReview { get; set; }
    /// <summary>Why <see cref="NeedsInstructorReview"/> was set, in plain words for the instructor.</summary>
    public string? ReviewReason { get; set; }
    public DateTimeOffset? ReviewFlaggedAt { get; set; }
    /// <summary>
    /// The AI mode the attempt started in, "live" or "mock" (GAD-T802): it keeps it, and is graded in it, whatever the platform
    /// admin switches the server to meanwhile. Null for attempts started before it was recorded (they follow the server's mode).
    /// </summary>
    public string? AiMode { get; set; }
    /// <summary>
    /// The closing reflection (GAD-T817, Gadfly.Server.Sessions.ClosingReflection): null when it was never offered, else Pending,
    /// Answered or Skipped. Offered once, when the examiner ends the exam; it is not a turn and never reaches a judge or grade. An answered
    /// reflection appears in the student's own published result (GAD-T821), never in a staff report.
    /// </summary>
    public string? ClosingReflectionState { get; set; }
    /// <summary>The student's reflection, word for word (null when skipped or not yet answered); redacted with the answers.</summary>
    public string? ClosingReflectionText { get; set; }
    /// <summary>"voice", or "text" under the typed-answer accommodation.</summary>
    public string? ClosingReflectionMode { get; set; }
    /// <summary>When the student answered or skipped the reflection.</summary>
    public DateTimeOffset? ClosingReflectionAt { get; set; }
    public List<SessionTurn> Turns { get; set; } = [];
}

public sealed class SessionTurn : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid SessionId { get; set; }
    public ExamSession? Session { get; set; }
    public int Index { get; set; }
    public string ConceptKey { get; set; } = "";
    /// <summary>Gadfly.Engine.MoveKind name.</summary>
    public string Move { get; set; } = "";
    public string Question { get; set; } = "";
    public string? PlannerReason { get; set; }
    public string TargetClaimIdsJson { get; set; } = "[]";
    public DateTimeOffset AskedAt { get; set; }
    public string? AnswerText { get; set; }
    public string? AnswerMode { get; set; }
    public DateTimeOffset? AnswerStartedAt { get; set; }
    public DateTimeOffset? AnswerCompletedAt { get; set; }
    public string? WordsJson { get; set; }
    public string? SpeechMetricsJson { get; set; }
    /// <summary>Stored answer audio (MindAttic.Storage uid), deleted by retention.</summary>
    public string? AudioRef { get; set; }
    public double? MasteryAfter { get; set; }
}

public sealed class SessionClaim : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid SessionId { get; set; }
    public Guid TurnId { get; set; }
    public string ConceptKey { get; set; } = "";
    public string Quote { get; set; } = "";
    public string Normalized { get; set; } = "";
    public Guid? ContradictsClaimId { get; set; }
}

public sealed class Judgment : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid TurnId { get; set; }
    public double OverallScore { get; set; }
    public double Agreement { get; set; }
    public bool NeedsHumanReview { get; set; }
    public int RubricVersion { get; set; }
    public string Summary { get; set; } = "";
    /// <summary>JSON array of Gadfly.Engine.CriterionScore.</summary>
    public string CriteriaJson { get; set; } = "[]";
    /// <summary>"Reads like generated text" score (GAD-T59), 0..1; null until assessed.</summary>
    public double? TextStyleScore { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public List<JudgeVoteRecord> Votes { get; set; } = [];
}

public sealed class JudgeVoteRecord : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid JudgmentId { get; set; }
    public string ProviderId { get; set; } = "";
    public string Model { get; set; } = "";
    public double OverallScore { get; set; }
    public string Verdict { get; set; } = "";
}

public sealed class ConceptMasteryRecord : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid SessionId { get; set; }
    public string ConceptKey { get; set; } = "";
    public double Estimate { get; set; }
    public int TurnsOnConcept { get; set; }
    /// <summary>Gadfly.Engine.ConceptStatus name.</summary>
    public string Status { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}

public enum IntegritySeverity { Info, Low, Medium, High }

public sealed class IntegrityEvent : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid SessionId { get; set; }
    /// <summary>"webcam", "audio", "browser" or "text".</summary>
    public string Source { get; set; } = "";
    /// <summary>e.g. "face-absent", "multiple-faces", "offscreen-reading", "second-speaker", "tab-hidden".</summary>
    public string Type { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public double Confidence { get; set; }
    public IntegritySeverity Severity { get; set; }
    /// <summary>Plain-language explanation shown to the reviewer.</summary>
    public string Summary { get; set; } = "";
    public string? DataJson { get; set; }
    public Guid? TurnId { get; set; }
}

public sealed class SessionReport : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid SessionId { get; set; }
    /// <summary>AI recommendation, e.g. "mastered", "partial", "not-demonstrated".</summary>
    public string Recommendation { get; set; } = "";
    public double OverallScore { get; set; }
    public string ReportJson { get; set; } = "{}";
    public string Markdown { get; set; } = "";
    public string? IntegritySummaryJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class GradeDecision : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid SessionId { get; set; }
    public Guid DecidedByUserId { get; set; }
    public string Grade { get; set; } = "";
    public double? Score { get; set; }
    public string? Comment { get; set; }
    /// <summary>True when the instructor changed the AI recommendation.</summary>
    public bool OverridesRecommendation { get; set; }
    public DateTimeOffset DecidedAt { get; set; }
}

// ---------------------------------------------------------------- platform integration and operations

public sealed class ApiKey : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>First characters of the key, shown in the console to tell keys apart.</summary>
    public string Prefix { get; set; } = "";
    /// <summary>SHA-256 of the full key; the key itself is shown once and never stored.</summary>
    public string KeyHash { get; set; } = "";
    public string Scopes { get; set; } = "";
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

public sealed class Webhook : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public string Url { get; set; } = "";
    /// <summary>Signing secret, encrypted with ASP.NET Core Data Protection.</summary>
    public string ProtectedSecret { get; set; } = "";
    /// <summary>Comma-separated event names, e.g. "session.completed".</summary>
    public string Events { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

public enum DeliveryStatus { Pending, Delivered, Failed, GaveUp }

public sealed class WebhookDelivery : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid WebhookId { get; set; }
    public string EventType { get; set; } = "";
    public string PayloadJson { get; set; } = "{}";
    public int Attempt { get; set; }
    public DeliveryStatus Status { get; set; }
    public int? ResponseCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
}

public enum UsageKind { Llm, SpeechToText, TextToSpeech, Embedding }

public sealed class UsageEntry : ITenantOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid? SessionId { get; set; }
    public UsageKind Kind { get; set; }
    public string Provider { get; set; } = "";
    public string? Model { get; set; }
    /// <summary>Input tokens, audio seconds, or characters, by kind.</summary>
    public double InputUnits { get; set; }
    public double OutputUnits { get; set; }
    public decimal CostUsd { get; set; }
    public string? Purpose { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum JobState { Queued, Running, Succeeded, Failed, Cancelled }

/// <summary>A background job (GAD-T43). Not tenant-filtered: the worker sees every org's queue.</summary>
public sealed class Job
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? OrganizationId { get; set; }
    public string Kind { get; set; } = "";
    public string PayloadJson { get; set; } = "{}";
    public JobState State { get; set; }
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; } = 5;
    public DateTimeOffset RunAfter { get; set; }
    public string? LockedBy { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
    /// <summary>0..1.</summary>
    public double Progress { get; set; }
    public string? ProgressMessage { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
