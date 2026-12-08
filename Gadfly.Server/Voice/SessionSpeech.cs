using Gadfly.Engine;
using Gadfly.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Gadfly.Server.Voice;

/// <summary>
/// How one exam attempt is spoken and heard (GAD-T528, GAD-T554, GAD-T555): the attempt's exam language (<c>ExamSession.Language</c>)
/// and the student's primary language at the start (<c>ExamSession.PrimaryLanguage</c>, GAD-T534). Decided on the server when the exam
/// room arms the student, kept on their <see cref="VoiceGrants"/> grant, never taken from the browser.
/// <para>
/// <see cref="IsDefault"/> (an English exam by a student whose primary language is English or unknown) is exactly the behavior from
/// before localization, by the owner's rule: the recognizer language is the exam policy's as before, the examiner speaks through the
/// avatar library's own voice path, the fillers are the English lines and the endpointing is unchanged.
/// </para>
/// </summary>
public sealed record SessionSpeech(string ExamLanguage, string? PrimaryLanguage, VoiceCalibration? Calibration = null)
{
    /// <summary>English exam, English (or unknown) primary language: today's behavior, unchanged.</summary>
    public static readonly SessionSpeech Default = new(Engine.ExamLanguage.English, null);

    /// <summary>The exam language, normalized ("en", "ko").</summary>
    public string Language => Engine.ExamLanguage.Normalize(ExamLanguage);

    /// <summary>
    /// The student speaks the exam language as a second language (GAD-T554, GAD-T555): their primary language is known and is another
    /// one. A student with no language profile is treated as a native speaker of the exam language.
    /// </summary>
    public bool NonNative => !string.IsNullOrWhiteSpace(PrimaryLanguage) && Engine.ExamLanguage.Normalize(PrimaryLanguage) != Language;

    /// <summary>The primary language for grouping (monitoring, GAD-T554): the profile's, else the exam language.</summary>
    public string Primary => string.IsNullOrWhiteSpace(PrimaryLanguage) ? Language : Engine.ExamLanguage.Normalize(PrimaryLanguage);

    /// <summary>True for the unchanged, pre-localization behavior (see the type's remarks).</summary>
    public bool IsDefault => Engine.ExamLanguage.IsEnglish(Language) && !NonNative;

    /// <summary>
    /// The examiner's voice tier for this attempt (GAD-T415, GAD-T616, <see cref="Voice.VoiceTier"/>): the exam's, else the
    /// organization's; null when neither sets a known one (the deployment's model). It is not part of <see cref="IsDefault"/>, which is
    /// about languages: <see cref="ExaminerTts"/> reads it for every attempt, so an explicit tier applies to an English exam too.
    /// </summary>
    public string? VoiceTier { get; init; }

    /// <summary>
    /// The language the recognizer is told to expect (GAD-T529, GAD-T554). A non-English exam: the exam language (Scribe
    /// <c>language_code</c>, Whisper <c>language</c>, e.g. "ko"). An English exam by a non-native speaker: "en" always, so a Korean
    /// accent, or a Korean word or two, never makes the recognizer switch to transcribing Korean (auto-detection is what mishears an
    /// accent as another language). Otherwise the exam policy's own spoken language (null = detect), as before.
    /// </summary>
    public string? RecognizerLanguage(string? policyLanguage) =>
        !Engine.ExamLanguage.IsEnglish(Language) ? Language
        : NonNative ? Engine.ExamLanguage.English
        : policyLanguage;

    /// <summary>
    /// The attempt's examiner's own speaking speed (GAD-T726, <see cref="Gadfly.Server.Student.ExaminerOption.Speed"/>), or null for the
    /// voice's own. Set by the exam room once the examiner is resolved; not part of <see cref="IsDefault"/>, which is about languages.
    /// </summary>
    public double? ExaminerSpeed { get; init; }

    /// <summary>
    /// The speed the student picked with the room's slower/faster control (GAD-T873), or null while they haven't picked one. The browser
    /// only sends a preference; the room clamps it on the server (<see cref="ExaminerSpeedControl.Clamp"/>) before setting it here.
    /// </summary>
    public double? StudentSpeed { get; init; }

    /// <summary>
    /// The examiner's voice speed: the student's own choice (<see cref="StudentSpeed"/>, GAD-T873) when they made one (1 means the
    /// voice's own pace); else <see cref="VoiceSettings.PlainSpeechSpeed"/> (slightly slower than normal) for a non-native speaker
    /// (GAD-T555); else the examiner's own (<see cref="ExaminerSpeed"/>, GAD-T726); else null (the voice's own speed, as before).
    /// Always within ElevenLabs' 0.7 to 1.2.
    /// </summary>
    public double? Speed(VoiceSettings settings) =>
        StudentSpeed is { } chosen ? (Math.Abs(chosen - 1) > 0.001 ? Math.Clamp(chosen, 0.7, 1.2) : null)
        : NonNative && Math.Abs(settings.PlainSpeechSpeed - 1) > 0.001 ? settings.PlainSpeechSpeed
        : ExaminerSpeed is { } own && Math.Abs(own - 1) > 0.001 ? Math.Clamp(own, 0.7, 1.2)
        : null;

    /// <summary>
    /// The attempt's languages, tenant-scoped; <see cref="Default"/> when the session can't be found. Outside the default case the
    /// student's own voice calibration in the exam language (GAD-T594, <see cref="StudentLanguageProfile.ReadVoiceCalibration"/>) is
    /// read too, to start the end-of-answer silence from their own pauses (<see cref="VoiceSettings.EndCuesFor"/>).
    /// </summary>
    public static async Task<SessionSpeech> ForSessionAsync(GadflyDbContext db, Guid org, Guid session, CancellationToken ct)
    {
        var row = await (from s in db.ExamSessions.AsNoTracking()
                         where s.Id == session && s.OrganizationId == org
                         join e in db.Exams.AsNoTracking().Where(e => e.OrganizationId == org) on s.ExamId equals e.Id into exams
                         from e in exams.DefaultIfEmpty()
                         select new { s.Language, s.PrimaryLanguage, s.StudentUserId, StudentTier = s.VoiceTier, ExamTier = e == null ? null : e.VoiceTier }).FirstOrDefaultAsync(ct);
        if (row is null) return Default;
        // The voice tier is read before the default case returns (GAD-T616): an exam or organization may pick one for an English exam too.
        var organizationTier = Voice.VoiceTier.Find(row.ExamTier) is null
            ? await db.OrganizationSettings.AsNoTracking().Where(o => o.OrganizationId == org).Select(o => o.VoiceTier).FirstOrDefaultAsync(ct)
            : null;
        var speech = new SessionSpeech(Engine.ExamLanguage.Normalize(row.Language),
            string.IsNullOrWhiteSpace(row.PrimaryLanguage) ? null : Engine.ExamLanguage.Normalize(row.PrimaryLanguage))
        {
            // The student's own pick on the get-ready page comes first (GAD-T1035), then the exam's, then the organization's.
            VoiceTier = (Voice.VoiceTier.Find(row.StudentTier) ?? Voice.VoiceTier.Resolve(row.ExamTier, organizationTier))?.Id,
        };
        if (speech.IsDefault) return speech;
        var profile = await db.StudentLanguageProfiles.AsNoTracking()
            .Where(p => p.OrganizationId == org && p.UserId == row.StudentUserId).FirstOrDefaultAsync(ct);
        return profile?.ReadVoiceCalibration().TryGetValue(speech.Language, out var calibration) == true && calibration.Readings > 0
            ? speech with { Calibration = calibration } : speech;
    }
}
