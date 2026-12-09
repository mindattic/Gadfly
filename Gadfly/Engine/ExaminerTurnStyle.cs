namespace Gadfly.Engine;

/// <summary>How the examiner's spoken turns are written (GAD-T1090).</summary>
public enum ExaminerTurnStyle
{
    /// <summary>The fixed two-part turn: a quoted engagement, then one question for the planned move (GAD-T958).</summary>
    Structured,
    /// <summary>
    /// A free conversation: the model sees the whole dialogue as a conversation and the planner's decision as private notes, and
    /// replies to whatever the student said. The no-teaching, one-question and leak rules stay.
    /// </summary>
    Conversation,
}

/// <summary>Where the examiner's style is configured (GAD-T1090). The server reads it whenever it builds a session's engine.</summary>
public static class ExaminerSettings
{
    /// <summary><c>Conversation</c> (the default) or <c>Structured</c>.</summary>
    public const string StyleSetting = "Gadfly:Examiner:Style";
    /// <summary>The sampling temperature of a Conversation turn, 0 to 1 (default <see cref="DefaultTemperature"/>).</summary>
    public const string TemperatureSetting = "Gadfly:Examiner:Temperature";
    /// <summary>The most tokens a Conversation turn may run to (default <see cref="DefaultMaxTokens"/>).</summary>
    public const string MaxTokensSetting = "Gadfly:Examiner:MaxTokens";

    public const double DefaultTemperature = 0.7;
    public const int DefaultMaxTokens = 400;

    /// <summary>The configured style; anything but "Structured" (absent, misspelt) is the default, Conversation.</summary>
    public static ExaminerTurnStyle Style(string? configured) =>
        string.Equals(configured?.Trim(), nameof(ExaminerTurnStyle.Structured), StringComparison.OrdinalIgnoreCase)
            ? ExaminerTurnStyle.Structured : ExaminerTurnStyle.Conversation;

    public static double Temperature(string? configured) =>
        double.TryParse(configured, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) && t is >= 0 and <= 1
            ? t : DefaultTemperature;

    public static int MaxTokens(string? configured) => Whole(configured, DefaultMaxTokens, 100, 2000);

    private static int Whole(string? configured, int fallback, int min, int max) =>
        int.TryParse(configured, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= min && n <= max
            ? n : fallback;
}
