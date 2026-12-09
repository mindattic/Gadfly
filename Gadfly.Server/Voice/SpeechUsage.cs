using System.Text.Json.Nodes;
using Gadfly.Server.Data;
using Gadfly.Server.Diagnostics;
using Gadfly.Server.Platform;
using Gadfly.Server.Tenancy;

namespace Gadfly.Server.Voice;

/// <summary>
/// Meters the examiner's voice (GAD-T1086): one text-to-speech usage row per line a provider actually synthesized, through
/// <see cref="UsageMeter.StageSpeech"/>, against the organization and session of the call in progress (<see cref="ApiCallScope"/>, the
/// same tag the voice timings use). A line replayed from a phrase cache reaches no provider and so is never recorded. Only live voice
/// is metered: mock mode bills nothing.
/// </summary>
public sealed class SpeechUsage(IServiceScopeFactory scopes, UsageMeter meter, VoiceSettings settings, ILogger<SpeechUsage> log)
{
    /// <summary>Records one synthesized line; the row is written in the background so speech never waits on the database.</summary>
    public void Record(string provider, string? model, int characters, double audioSeconds)
    {
        if (settings.Mode != VoiceMode.Live || (characters <= 0 && audioSeconds <= 0)) return;
        var context = ApiCallScope.Current;
        if (context?.OrganizationId is not { } organization)
        {
            // A line warmed before any session is tagged: there is no organization to charge it to.
            log.LogDebug("A {Provider} line of {Characters} characters was spoken outside a session and is not metered.", provider, characters);
            return;
        }
        var session = context.SessionId;
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopes.CreateScopeFor(TenantSnapshot.System);
                var db = scope.ServiceProvider.GetRequiredService<GadflyDbContext>();
                meter.StageSpeech(db, organization, session, provider, model, characters, audioSeconds);
                await db.SaveChangesAsync();
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "The examiner's {Provider} speech usage for session {Session} could not be recorded.", provider, session);
            }
        });
    }
}

/// <summary>
/// Meters every ElevenLabs text-to-speech request the examiner's client sends (GAD-T1086): the characters of the request's
/// <c>text</c>, which is what ElevenLabs bills, once the request is accepted. It sits on the named client, so the library's own
/// voice and each session client of <see cref="ExaminerTts"/> are both counted, and a cached line (no request) is not.
/// </summary>
public sealed class ElevenLabsUsageHandler(SpeechUsage usage) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var (characters, model) = await SpokenAsync(request, cancellationToken);
        var response = await base.SendAsync(request, cancellationToken);
        if (characters > 0 && response.IsSuccessStatusCode) usage.Record(UsageMeter.ElevenLabs, model, characters, 0);
        return response;
    }

    private static async Task<(int Characters, string? Model)> SpokenAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method != HttpMethod.Post || request.Content is null
            || request.RequestUri?.AbsolutePath.Contains("/text-to-speech/", StringComparison.OrdinalIgnoreCase) != true)
            return (0, null);
        try
        {
            await request.Content.LoadIntoBufferAsync(ct);
            var json = JsonNode.Parse(await request.Content.ReadAsStringAsync(ct));
            return (json?["text"]?.GetValue<string>()?.Length ?? 0, json?["model_id"]?.GetValue<string>());
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            return (0, null);
        }
    }
}
