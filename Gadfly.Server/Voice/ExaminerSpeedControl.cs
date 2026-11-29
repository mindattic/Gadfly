namespace Gadfly.Server.Voice;

/// <summary>
/// The student's examiner speed control (GAD-T873): "Slower" and "Faster" in the exam room and the practice, 0.8x to 1.2x in steps of
/// 0.1, inside ElevenLabs' own <c>voice_settings.speed</c> range (0.7 to 1.2). The browser only remembers a preference
/// (device-prefs.js <c>getSpeed</c>/<c>setSpeed</c>); every value it sends is passed through <see cref="Clamp"/> here before it reaches
/// <see cref="SessionSpeech.StudentSpeed"/>, and the voice is then chosen by the same per-session path as before
/// (<see cref="ExaminerTts.For"/>, enforced by <see cref="VoiceHubFilter"/>).
/// </summary>
public static class ExaminerSpeedControl
{
    /// <summary>The slowest the student can pick.</summary>
    public const double Min = 0.8;

    /// <summary>The fastest the student can pick (ElevenLabs' own upper bound).</summary>
    public const double Max = 1.2;

    /// <summary>One press of Slower or Faster.</summary>
    public const double Step = 0.1;

    /// <summary>A preference from the browser, snapped to the nearest step and kept within <see cref="Min"/>..<see cref="Max"/>; null when it is not a number.</summary>
    public static double? Clamp(double? value)
    {
        if (value is not { } v || !double.IsFinite(v)) return null;
        return Math.Round(Math.Clamp(Math.Round(v / Step) * Step, Min, Max), 1);
    }

    /// <summary>The speed the examiner speaks at now, as the control shows it: the session's speed, else the voice's own (1).</summary>
    public static double Current(SessionSpeech speech, VoiceSettings settings) =>
        Clamp(speech.Speed(settings) ?? 1.0) ?? 1.0;

    /// <summary>One step slower (<paramref name="direction"/> below 0) or faster from <paramref name="current"/>, within the range.</summary>
    public static double Next(double current, int direction) =>
        Clamp(current + Math.Sign(direction) * Step) ?? 1.0;
}
