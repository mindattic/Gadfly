using Gadfly.Socrates;
using Gadfly.Socrates.Mock;
using MindAttic.Legion;

namespace Gadfly.Server.Tours;

/// <summary>
/// The recorded tour (GAD-T1128): started with <c>--tour</c> (<c>Gadfly:Tour=true</c>), a simulated examinee answers Gadfly's questions so a
/// screen recording shows a whole cross-examination with nobody at the keyboard. The examinee is one LLM call per question through Legion,
/// on the cheapest tier, for at most <see cref="MaxTurns"/> questions; it types its answers into the exam room at <see cref="CharsPerSecond"/>.
/// </summary>
public sealed class TourSettings
{
    public const string Argument = "--tour";
    public const string Section = "Gadfly:Tour";

    public bool Enabled { get; init; }
    /// <summary>The harmless public topic the tour exam is about.</summary>
    public string Topic { get; init; } = "Photosynthesis";
    /// <summary>The source notes the tour exam is built from, a file under <c>Demo/Material</c>.</summary>
    public string Material { get; init; } = "photosynthesis.md";
    /// <summary>The tour's own throwaway database on the same server (GAD-T1129): recreated on every start, so its name must say "tour".</summary>
    public string Database { get; init; } = "GadflyTour";
    /// <summary>Who the simulated examinee is, in a sentence: the system prompt of every answer.</summary>
    public string Persona { get; init; } =
        "You are a curious high-school student sitting an oral exam. You know the basics well, are hazy on some details, "
        + "and answer in your own words in two to four plain sentences, sometimes admitting what you are unsure of.";
    /// <summary>How many questions the examinee answers before the tour ends the exam: about 30 s each, so twelve fill most of a seven-minute recording.</summary>
    public int MaxTurns { get; init; } = 12;
    public double CharsPerSecond { get; init; } = 18;
    /// <summary>The longest answer the examinee may give, in tokens: keeps each call cheap.</summary>
    public int MaxAnswerTokens { get; init; } = 220;
    /// <summary>How long a question stays on screen before the examinee starts answering it, in seconds.</summary>
    public double ReadSeconds { get; init; } = 2;
    /// <summary>How long the ended card, the results page and the history page each stay on screen before the tour moves on, in seconds.</summary>
    public double PageSeconds { get; init; } = 6;

    /// <summary>The consent the tour records for its simulated examinee, who never sees the get-ready page: a hash of this text.</summary>
    public const string ConsentText = "Gadfly tour: a simulated examinee sits this exam; no person, microphone or camera is involved.";
    public static string ConsentSha256 => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(ConsentText)));

    /// <summary>The signed-in user is the tour's simulated examinee: tour mode is on and the user is the student it seeded.</summary>
    public bool IsTourStudent(TourState state, Guid? userId) => Enabled && userId is { } id && id != Guid.Empty && id == state.StudentId;

    /// <summary><c>--tour</c> on the command line switches the tour on, as <c>Gadfly:Tour=true</c> would.
    /// In tour mode the connection string is pointed at the tour's own database, so nothing the tour does reaches real data.</summary>
    public static void Apply(IConfigurationManager config, string[] args)
    {
        if (args.Contains(Argument, StringComparer.OrdinalIgnoreCase)) config[Section] = "true";
        var settings = From(config);
        if (settings.Enabled)
            config["ConnectionStrings:" + Data.GadflyDatabase.ConnectionStringName] = TourConnectionString(Data.GadflyDatabase.Resolve(config), settings.Database);
    }

    /// <summary>The real connection string with its database swapped for the tour's; refused unless the tour's name says "tour" and differs.</summary>
    public static string TourConnectionString(string connectionString, string database)
    {
        var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString);
        if (!database.Contains("tour", StringComparison.OrdinalIgnoreCase) || string.Equals(builder.InitialCatalog, database, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{Section}:Database must name a database of its own with \"tour\" in its name (got \"{database}\").");
        builder.InitialCatalog = database;
        return builder.ConnectionString;
    }

    /// <summary><c>Gadfly:Tour</c> is either <c>true</c> or a section with <c>Enabled</c> and the settings above.</summary>
    public static TourSettings From(IConfiguration config)
    {
        var section = config.GetSection(Section);
        var on = bool.TryParse(section.Value, out var flag) ? flag : section.GetValue("Enabled", false);
        var defaults = new TourSettings();
        return new TourSettings
        {
            Enabled = on,
            Topic = section["Topic"] is { Length: > 0 } topic ? topic : defaults.Topic,
            Material = section["Material"] is { Length: > 0 } material ? material : defaults.Material,
            Database = section["Database"] is { Length: > 0 } database ? database : defaults.Database,
            Persona = section["Persona"] is { Length: > 0 } persona ? persona : defaults.Persona,
            MaxTurns = Math.Clamp(section.GetValue("MaxTurns", defaults.MaxTurns), 1, 30),
            CharsPerSecond = Math.Clamp(section.GetValue("CharsPerSecond", defaults.CharsPerSecond), 2, 200),
            MaxAnswerTokens = Math.Clamp(section.GetValue("MaxAnswerTokens", defaults.MaxAnswerTokens), 40, 1000),
            ReadSeconds = Math.Clamp(section.GetValue("ReadSeconds", defaults.ReadSeconds), 0, 30),
            PageSeconds = Math.Clamp(section.GetValue("PageSeconds", defaults.PageSeconds), 1, 60),
        };
    }
}

/// <summary>One question the examinee was asked and what it answered, oldest first.</summary>
public sealed record TourExchange(string Question, string Answer);

/// <summary>
/// The simulated examinee (GAD-T1128): writes the next answer to Gadfly's question in character. Live, one call to the first keyed trusted
/// provider on <see cref="ModelTier.Low"/>; on the mock panel (or when the call fails) a short canned answer, so the tour never stalls.
/// </summary>
public sealed class TourExaminee(TourSettings settings, IPanelInfo panel, LegionVotingClient legion, ILogger<TourExaminee> log)
{
    public TourSettings Settings => settings;

    public async Task<string> AnswerAsync(string question, IReadOnlyList<TourExchange> earlier, CancellationToken ct)
    {
        if (!panel.IsMock && PickProvider(legion.KeyedProviders) is { } provider)
        {
            try
            {
                var model = LlmProviderCatalog.GetTieredModel(provider, ModelTier.Low) ?? "";
                var text = await legion.CallOneAsync(provider, model, SystemPrompt(settings), UserMessage(settings.Topic, question, earlier),
                    settings.MaxAnswerTokens, 0.7, ct);
                if (Clean(text) is { Length: > 0 } answer) return answer;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "The tour examinee's {Provider} call failed; answering with a canned line.", provider);
            }
        }
        return CannedAnswer(earlier.Count);
    }

    /// <summary>The first keyed provider Gadfly trusts, in the trusted order; null when none is keyed.</summary>
    public static string? PickProvider(IEnumerable<string> keyed) =>
        LegionTierResolver.TrustedProviderIds.FirstOrDefault(t => keyed.Contains(t, StringComparer.OrdinalIgnoreCase));

    public static string SystemPrompt(TourSettings s) =>
        s.Persona + " Reply with the answer only: no greeting, no stage directions, no markdown, no quotation marks.";

    public static string UserMessage(string topic, string question, IReadOnlyList<TourExchange> earlier)
    {
        var lines = new List<string> { $"The exam is about: {topic}." };
        if (earlier.Count > 0)
        {
            lines.Add("Earlier in the exam:");
            foreach (var e in earlier) lines.Add($"Examiner: {e.Question}\nYou: {e.Answer}");
        }
        lines.Add($"The examiner now asks: {question}");
        lines.Add("Your answer:");
        return string.Join("\n", lines);
    }

    /// <summary>The reply as one paragraph without wrapping quotes or a leading speaker label.</summary>
    public static string Clean(string? reply)
    {
        var text = string.Join(" ", (reply ?? "").Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (text.StartsWith("You:", StringComparison.OrdinalIgnoreCase)) text = text[4..].TrimStart();
        return text.Trim('"', '\u201C', '\u201D', ' ');
    }

    private static readonly string[] Canned =
    [
        "I think it is about how the parts fit together: each step feeds the next, so if one changes, what comes out changes too.",
        "I'm not completely sure, but I remember it depends on light and water, and the result is stored energy the plant can use later.",
        "An example would be a leaf in shade compared with one in sunlight: the sunny one makes more, up to a point.",
        "I would check it by changing one thing at a time and seeing what happens, because otherwise you can't tell which cause mattered.",
        "Honestly I don't know that detail. I could guess, but I would rather say I'm unsure.",
    ];

    public static string CannedAnswer(int turn) => Canned[Math.Abs(turn) % Canned.Length];
}

/// <summary>Typing at a visible pace (GAD-T1128): the answer box fills a few characters at a time, word by word.</summary>
public static class TypingPace
{
    /// <summary>The text typed so far after each keystroke group, with how long to wait before showing it.</summary>
    public static IEnumerable<(string Shown, TimeSpan Delay)> Frames(string text, double charsPerSecond)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        var perChar = 1.0 / Math.Max(1, charsPerSecond);
        var start = 0;
        while (start < text.Length)
        {
            // Up to and including the next space (a word at a time), at most six characters.
            var end = Math.Min(text.Length, start + 6);
            var space = text.IndexOf(' ', start, end - start);
            if (space >= 0) end = space + 1;
            yield return (text[..end], TimeSpan.FromSeconds(perChar * (end - start)));
            start = end;
        }
    }
}
