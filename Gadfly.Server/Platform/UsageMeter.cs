using Gadfly.Server.Data;
using Gadfly.Socrates;
using Microsoft.EntityFrameworkCore;

namespace Gadfly.Server.Platform;

/// <summary>Price of one provider's tokens, USD per million.</summary>
public sealed record TokenPrice(decimal InputPerMillion, decimal OutputPerMillion);

/// <summary>
/// Turns metered panel calls, and the examiner's spoken lines (<see cref="StageSpeech"/>, GAD-T1086), into UsageEntry rows with an
/// estimated cost (GAD-T47). Prices come from
/// configuration (<c>Gadfly:Prices:&lt;provider&gt;:InputPerMillion</c> / <c>OutputPerMillion</c>, optionally
/// per model as <c>Gadfly:Prices:&lt;provider&gt;:&lt;model&gt;:...</c>); a provider with no configured price
/// uses the rough fallback below. Token counts are provider-reported (Legion 28, GAD-T154) when the
/// call's <see cref="PanelCall.Estimated"/> is false and character estimates otherwise; the cost is always an estimate from the
/// configured price, and the admin console says so.
/// </summary>
public sealed class UsageMeter(IConfiguration configuration, TimeProvider clock)
{
    /// <summary>Rough fallbacks (USD per million tokens) used only when nothing is configured.</summary>
    private static readonly IReadOnlyDictionary<string, TokenPrice> Fallback = new Dictionary<string, TokenPrice>(StringComparer.OrdinalIgnoreCase)
    {
        ["claude"] = new(3m, 15m),
        ["openai"] = new(2.5m, 10m),
        ["gemini"] = new(1.25m, 5m),
        ["deepseek"] = new(0.3m, 1.2m),
    };

    public TokenPrice PriceOf(string provider, string model)
    {
        var perModel = configuration.GetSection($"Gadfly:Prices:{provider}:{model}");
        var perProvider = configuration.GetSection($"Gadfly:Prices:{provider}");
        TokenPrice? Read(IConfigurationSection s) =>
            decimal.TryParse(s["InputPerMillion"], System.Globalization.CultureInfo.InvariantCulture, out var i)
            && decimal.TryParse(s["OutputPerMillion"], System.Globalization.CultureInfo.InvariantCulture, out var o)
                ? new TokenPrice(i, o) : null;
        return Read(perModel) ?? Read(perProvider) ?? Fallback.GetValueOrDefault(provider) ?? new TokenPrice(1m, 4m);
    }

    /// <summary>Adds usage rows for <paramref name="calls"/> to <paramref name="db"/> (not saved), one per provider/model/kind.</summary>
    public void Stage(GadflyDbContext db, Guid organizationId, Guid? sessionId, IReadOnlyList<PanelCall> calls, string purpose)
    {
        List<PanelCall> snapshot;
        lock (calls) snapshot = [.. calls];
        var now = clock.GetUtcNow();
        foreach (var g in snapshot.GroupBy(c => (c.ProviderId, c.Model, c.Kind)))
        {
            var input = g.Sum(c => c.InputTokens);
            var output = g.Sum(c => c.OutputTokens);
            var price = PriceOf(g.Key.ProviderId, g.Key.Model);
            db.UsageEntries.Add(new UsageEntry
            {
                OrganizationId = organizationId,
                SessionId = sessionId,
                Kind = UsageKind.Llm,
                Provider = g.Key.ProviderId,
                Model = g.Key.Model.Length > 120 ? g.Key.Model[..120] : g.Key.Model,
                InputUnits = input,
                OutputUnits = output,
                CostUsd = Math.Round((input * price.InputPerMillion + output * price.OutputPerMillion) / 1_000_000m, 6),
                Purpose = $"{purpose}:{g.Key.Kind}"[..Math.Min(60, purpose.Length + 1 + g.Key.Kind.Length)],
                CreatedAt = now,
            });
        }
    }

    /// <summary>Price of one speech provider's output (GAD-T1086): USD per minute of audio and per 1,000 characters spoken; either may be 0.</summary>
    public sealed record SpeechPrice(decimal PerMinute, decimal PerThousandCharacters);

    /// <summary>The Gemini voice tier's provider name in usage rows, apart from <c>gemini</c> (the panel's text model).</summary>
    public const string GeminiVoice = "gemini-voice";
    public const string ElevenLabs = "elevenlabs";

    /// <summary>
    /// Fallbacks used only when nothing is configured: Gemini Live's audio output ($12 per million tokens, about $0.018 a minute) and
    /// ElevenLabs Flash's $0.04 per 1,000 characters, both from docs/research/gemini-4-live.md.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, SpeechPrice> SpeechFallback = new Dictionary<string, SpeechPrice>(StringComparer.OrdinalIgnoreCase)
    {
        [GeminiVoice] = new(0.018m, 0m),
        [ElevenLabs] = new(0m, 0.04m),
    };

    /// <summary>
    /// The price of the examiner's speech (GAD-T1086): <c>Gadfly:Prices:&lt;provider&gt;:PerMinute</c> and
    /// <c>PerThousandCharacters</c>, optionally per model as <c>Gadfly:Prices:&lt;provider&gt;:&lt;model&gt;:...</c>, each falling back
    /// to the provider's, then to <see cref="SpeechFallback"/>.
    /// </summary>
    public SpeechPrice SpeechPriceOf(string provider, string? model)
    {
        var fallback = SpeechFallback.GetValueOrDefault(provider) ?? new SpeechPrice(0m, 0m);
        decimal Read(string name, decimal otherwise) =>
            (string.IsNullOrEmpty(model) ? null : Parse(configuration[$"Gadfly:Prices:{provider}:{model}:{name}"]))
            ?? Parse(configuration[$"Gadfly:Prices:{provider}:{name}"]) ?? otherwise;
        static decimal? Parse(string? value) =>
            decimal.TryParse(value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d) && d >= 0 ? d : null;
        return new SpeechPrice(Read("PerMinute", fallback.PerMinute), Read("PerThousandCharacters", fallback.PerThousandCharacters));
    }

    /// <summary>
    /// Adds one text-to-speech usage row to <paramref name="db"/> (not saved) for a line the examiner spoke (GAD-T1086):
    /// <paramref name="characters"/> are the input units, and the cost is the audio's minutes and the characters at
    /// <see cref="SpeechPriceOf"/>. It counts toward the organization's usage and monthly quota like any other row.
    /// </summary>
    public UsageEntry StageSpeech(GadflyDbContext db, Guid organizationId, Guid? sessionId, string provider, string? model, int characters,
        double audioSeconds)
    {
        var entry = SpeechEntry(organizationId, sessionId, provider, model, characters, audioSeconds);
        db.UsageEntries.Add(entry);
        return entry;
    }

    /// <summary>The row <see cref="StageSpeech"/> adds.</summary>
    public UsageEntry SpeechEntry(Guid organizationId, Guid? sessionId, string provider, string? model, int characters, double audioSeconds)
    {
        var price = SpeechPriceOf(provider, model);
        return new UsageEntry
        {
            OrganizationId = organizationId,
            SessionId = sessionId,
            Kind = UsageKind.TextToSpeech,
            Provider = provider,
            Model = model is { Length: > 120 } ? model[..120] : model,
            InputUnits = characters,
            CostUsd = Math.Round((decimal)audioSeconds / 60m * price.PerMinute + characters / 1000m * price.PerThousandCharacters, 6),
            Purpose = audioSeconds > 0
                ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"examiner voice:{audioSeconds:F1}s")
                : "examiner voice",
            CreatedAt = clock.GetUtcNow(),
        };
    }

    /// <summary>This calendar month's estimated spend for the organization, and its quota if one is set.</summary>
    public async Task<(decimal Spent, decimal? Quota)> MonthAsync(GadflyDbContext db, Guid organizationId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var start = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var spent = await db.UsageEntries.IgnoreQueryFilters()
            .Where(u => u.OrganizationId == organizationId && u.CreatedAt >= start).SumAsync(u => (decimal?)u.CostUsd, ct) ?? 0m;
        var quota = await db.OrganizationSettings.Where(s => s.OrganizationId == organizationId).Select(s => s.MonthlyCostQuotaUsd).FirstOrDefaultAsync(ct);
        return (spent, quota);
    }
}
