using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Avatar.ElevenLabs;

namespace Gadfly.Server.Voice;

/// <summary>
/// PREVIEW (GAD-T1034, GAD-T1086): the examiner's voice from Google's Gemini 4 Live (<c>gemini-4-live</c>, the Gemini Live API, preview since
/// 2026-12-02), offered as the <see cref="VoiceTier.Gemini"/> tier beside ElevenLabs. Gemini Live is a conversational speech model, not a
/// text-to-speech endpoint, so each line is spoken by opening one Live session whose system instruction says to read the user's text
/// aloud word for word and nothing else, sending the text as one turn, and streaming the audio it answers with.
/// <para>
/// What the examiner's path needs and how it is met: audio as the library's PCM rate (Gemini sends 16-bit mono at 24 kHz; it is
/// resampled to <see cref="ElevenLabsOptions.OutputFormat"/>'s rate), and word timings for the captions and the orb's pulse, which
/// Gemini does not give: they are estimated from the text (each word's share of the characters over a speaking rate) and sent with the
/// first audio; a fixed line (<c>cacheable</c>) is synthesized whole, its timings rescaled to the audio's real length, and kept in
/// memory per model, voice and text (capped, shared by concurrent first calls). The rate is read from each part's mime type (24 kHz
/// when it names none). Mock voice mode never opens a socket: it returns silence with the same estimated timings.
/// </para>
/// <para>
/// Spend and failure (GAD-T1086): each line Gemini spoke is metered on its output audio seconds (<see cref="SpeechUsage"/>; a cached
/// replay is not). A line that fails, hangs past <see cref="Timeout"/> or comes back silent throws, and <see cref="ExaminerTts"/>
/// reports it here: <see cref="BreakerFailures"/> in a row take the tier down for <see cref="BreakerDownFor"/>, during which its lines
/// are spoken by the ElevenLabs voice on the server.
/// </para>
/// <para>
/// Configuration: the tier is offered only with <c>Gadfly:Voice:Gemini:Enabled</c> true and the key
/// <c>MindAttic:Vault:LLM:gemini:apiKey</c> (Vault) set, sent as the <c>x-goog-api-key</c> header; <c>Gadfly:Voice:Gemini:Model</c> (default
/// <c>gemini-4-live</c>), <c>Gadfly:Voice:Gemini:Voice</c> (a preset voice name, default <c>Kore</c>) and <c>Gadfly:Voice:Gemini:Endpoint</c>
/// override the defaults.
/// </para>
/// </summary>
public sealed class GeminiLiveTts(IConfiguration config, VoiceSettings settings, SpeechUsage usage, TimeProvider clock, ILogger<GeminiLiveTts> log)
{
    public const string DefaultModel = "gemini-4-live";
    public const string DefaultVoice = "Kore";
    public const int GeminiSampleRate = 24000;
    public const string DefaultEndpoint =
        "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";

    /// <summary>Milliseconds per character at the examiner's normal pace (about 15 characters a second), for the estimated timings.</summary>
    public const double MsPerChar = 66;

    public const string ReadAloudInstruction =
        "You are a text-to-speech voice for a spoken oral exam. Read the user's message aloud exactly as written, word for word, "
        + "in a calm, clear, warm examiner's voice. Do not answer it, comment on it, add, drop or change any word, or say anything else.";

    /// <summary>The Vault setting that holds the key (GAD-T1086: named here so <see cref="VoiceSettings"/> can check it is set).</summary>
    public const string ApiKeySetting = "MindAttic:Vault:LLM:gemini:apiKey";

    // Fixed lines, whole, per model, voice and text (GAD-T1086): the speed is not in the key because it does not change Gemini's audio,
    // and the entry is the synthesis itself, so two first calls for one line share it. Oldest entries go first past CacheMaxEntries.
    private readonly ConcurrentDictionary<(string Model, string Voice, string Text), Lazy<Task<SpeechChunk>>> _cache = new();
    private readonly ConcurrentQueue<(string Model, string Voice, string Text)> _cacheOrder = new();

    // The circuit breaker (GAD-T1086).
    private readonly object _gate = new();
    private int _failures;
    private DateTimeOffset? _downUntil;
    private string? _lastError;

    public string Model => config["Gadfly:Voice:Gemini:Model"] is { Length: > 0 } m ? m : DefaultModel;
    public string Voice => config["Gadfly:Voice:Gemini:Voice"] is { Length: > 0 } v ? v : DefaultVoice;
    private string Endpoint => config["Gadfly:Voice:Gemini:Endpoint"] is { Length: > 0 } e ? e : DefaultEndpoint;
    private string? ApiKey => config[ApiKeySetting] is { Length: > 0 } k ? k : null;

    /// <summary>Fixed lines kept in memory (<c>Gadfly:Voice:Gemini:CacheMaxEntries</c>, default 500).</summary>
    public int CacheMaxEntries => (int)Number("CacheMaxEntries", 1, 100_000, 500);
    /// <summary>Failed lines in a row that take the tier down (<c>Gadfly:Voice:Gemini:BreakerFailures</c>, default 3).</summary>
    public int BreakerFailures => (int)Number("BreakerFailures", 1, 100, 3);
    /// <summary>How long the tier stays down before it is tried again (<c>Gadfly:Voice:Gemini:BreakerMinutes</c>, default 5).</summary>
    public TimeSpan BreakerDownFor => TimeSpan.FromMinutes(Number("BreakerMinutes", 0.1, 1440, 5));
    /// <summary>The longest wait for Gemini to connect or send its next audio before the line counts as failed
    /// (<c>Gadfly:Voice:Gemini:TimeoutSeconds</c>, default 4): short, so a hang is handed to the fallback before the browser gives up.</summary>
    public TimeSpan Timeout => TimeSpan.FromSeconds(Number("TimeoutSeconds", 1, 60, 4));

    private double Number(string name, double min, double max, double otherwise) =>
        double.TryParse(config[$"Gadfly:Voice:Gemini:{name}"], System.Globalization.CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)
            ? Math.Clamp(n, min, max) : otherwise;

    /// <summary>Whether <paramref name="modelId"/> is a Gemini voice model (the <see cref="VoiceTier.Gemini"/> tier's), not an ElevenLabs one.</summary>
    public static bool IsGeminiModel(string? modelId) => modelId?.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>True while the breaker is open (GAD-T1086): the tier's lines are spoken by the fallback instead of being tried here.</summary>
    public bool IsDown { get { lock (_gate) return _downUntil is { } until && clock.GetUtcNow() < until; } }

    /// <summary>A line failed (not one the caller stopped). The <see cref="BreakerFailures"/>th in a row opens the breaker for
    /// <see cref="BreakerDownFor"/>, logged once as an error; a failed retry after that keeps it open without another error.</summary>
    public void ReportFailure(Exception ex)
    {
        lock (_gate)
        {
            _failures++;
            _lastError = ex.Message.Length > 200 ? ex.Message[..200] : ex.Message;
            if (_failures < BreakerFailures)
            {
                log.LogWarning(ex, "A Gemini voice line failed ({Failures} in a row).", _failures);
                return;
            }
            var wasOpen = _downUntil is not null;
            _downUntil = clock.GetUtcNow() + BreakerDownFor;
            if (!wasOpen)
                log.LogError(ex, "The Gemini voice tier is down after {Failures} failed lines in a row; its lines use the fallback voice for {Minutes} minutes, then it is tried again.",
                    _failures, BreakerDownFor.TotalMinutes);
        }
    }

    /// <summary>A line was spoken: the failure count starts over and an open breaker closes.</summary>
    public void ReportSuccess()
    {
        lock (_gate)
        {
            if (_downUntil is not null) log.LogInformation("The Gemini voice tier is back up; its lines are spoken by Gemini again.");
            _failures = 0;
            _downUntil = null;
        }
    }

    /// <summary>The tier's state for <c>/healthz/providers</c> (GAD-T1086): names and states, never the key.</summary>
    public object Health()
    {
        lock (_gate)
        {
            var down = _downUntil is { } until && clock.GetUtcNow() < until;
            return new
            {
                provider = "gemini-voice",
                model = Model,
                enabled = settings.GeminiEnabled,
                configured = settings.GeminiConfigured,
                state = !settings.GeminiAvailable ? "off" : down ? "down" : _failures > 0 ? "failing" : "up",
                consecutiveFailures = _failures,
                downUntil = down ? _downUntil : null,
                lastError = _lastError,
            };
        }
    }

    /// <summary>
    /// Speaks <paramref name="text"/> as PCM at <paramref name="sampleRate"/> Hz, with estimated word timings. A fixed line
    /// (<paramref name="cacheable"/>) comes whole, from the cache once it is there. Throws when Gemini fails, hangs or sends no audio.
    /// </summary>
    public async IAsyncEnumerable<SpeechChunk> StreamAsync(string text, int sampleRate, double? speed, bool cacheable,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var estimate = EstimateTimings(text, speed);
        if (settings.Mode == VoiceMode.Mock)
        {
            var ms = estimate.Count == 0 ? 0 : estimate[^1].StartMs + estimate[^1].DurationMs;
            yield return new SpeechChunk(new byte[(int)(ms * sampleRate / 1000) * 2], estimate);
            yield break;
        }
        if (cacheable)
        {
            yield return await CachedAsync(text, sampleRate, ct).ConfigureAwait(false);
            yield break;
        }
        await foreach (var chunk in SynthesizeAsync(text, sampleRate, estimate, ct).ConfigureAwait(false)) yield return chunk;
    }

    /// <summary>The fixed line <paramref name="text"/>, whole: synthesized once however many callers ask at the same moment.</summary>
    private Task<SpeechChunk> CachedAsync(string text, int sampleRate, CancellationToken ct)
    {
        var key = (Model, Voice, text);
        var entry = _cache.GetOrAdd(key, k => new Lazy<Task<SpeechChunk>>(() => WholeAsync(k, sampleRate)));
        return entry.Value.WaitAsync(ct);
    }

    private async Task<SpeechChunk> WholeAsync((string Model, string Voice, string Text) key, int sampleRate)
    {
        try
        {
            // Not the first caller's token: the other callers, and the cache, still want the line if that caller stops.
            using var audio = new MemoryStream();
            await foreach (var chunk in SynthesizeAsync(key.Text, sampleRate, [], CancellationToken.None).ConfigureAwait(false))
                audio.Write(chunk.Audio);
            var whole = new SpeechChunk(audio.ToArray(), Rescale(EstimateTimings(key.Text, null), audio.Length / 2 * 1000.0 / sampleRate));
            _cacheOrder.Enqueue(key);
            while (_cache.Count > CacheMaxEntries && _cacheOrder.TryDequeue(out var oldest)) _cache.TryRemove(oldest, out _);
            return whole;
        }
        catch
        {
            _cache.TryRemove(key, out _);   // a failed line is not kept: the next call tries again
            throw;
        }
    }

    /// <summary>One Live session speaking <paramref name="text"/>; the audio Gemini sent is metered when it ends, however it ends.</summary>
    private async IAsyncEnumerable<SpeechChunk> SynthesizeAsync(string text, int sampleRate, IReadOnlyList<WordTiming> estimate,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var apiKey = ApiKey ?? throw new InvalidOperationException(
            $"The Gemini voice tier needs {ApiKeySetting} in Vault; it is not configured.");
        var sentWords = false;
        double secondsIn = 0;   // the audio Gemini sent, at its own rate: what Google bills
        Resampler? resampler = null;
        var timeout = Timeout;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // The wait for Gemini's next message; a caller's own stop stays a cancellation.
        async Task<T> Within<T>(Func<CancellationToken, Task<T>> step)
        {
            limit.CancelAfter(timeout);
            try { return await step(limit.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException && limit.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new TimeoutException($"Gemini Live did not answer within {timeout.TotalSeconds:0.#} s.", ex);
            }
            finally { if (!limit.IsCancellationRequested) limit.CancelAfter(System.Threading.Timeout.InfiniteTimeSpan); }
        }

        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        // The key goes in a header, not the URL (GAD-T1086), so it cannot end up in a logged or traced address.
        socket.Options.SetRequestHeader("x-goog-api-key", apiKey);
        try
        {
            var setup = await Within(async t =>
            {
                await socket.ConnectAsync(new Uri(Endpoint), t).ConfigureAwait(false);
                await SendAsync(socket, SetupMessage(Model, Voice), t).ConfigureAwait(false);
                return await ReceiveAsync(socket, t).ConfigureAwait(false);
            }).ConfigureAwait(false);
            if (setup?["setupComplete"] is null)
                throw new InvalidOperationException($"Gemini Live refused the session: {Describe(setup)}");
            await SendAsync(socket, TurnMessage(text), ct).ConfigureAwait(false);

            while (true)
            {
                var message = await Within(t => ReceiveAsync(socket, t)).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("Gemini Live closed the session before the line was spoken.");
                if (message["error"] is { } error) throw new InvalidOperationException($"Gemini Live: {error.ToJsonString()}");
                var content = message["serverContent"];
                if (content is null) continue;
                foreach (var part in content["modelTurn"]?["parts"]?.AsArray() ?? [])
                {
                    if (part?["inlineData"]?["data"]?.GetValue<string>() is not { Length: > 0 } data) continue;
                    var raw = Convert.FromBase64String(data);
                    var rate = RateOf(part["inlineData"]?["mimeType"]?.GetValue<string>());
                    secondsIn += raw.Length / 2.0 / rate;
                    var pcm = (resampler ??= new Resampler(rate, sampleRate)).Convert(raw);
                    if (pcm.Length == 0) continue;
                    yield return new SpeechChunk(pcm, sentWords ? [] : estimate);
                    sentWords = true;
                }
                if (content["turnComplete"]?.GetValue<bool>() == true || content["generationComplete"]?.GetValue<bool>() == true) break;
            }
            try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).ConfigureAwait(false); }
            catch (WebSocketException) { }
            // Gemini may choose to say nothing (docs/research/gemini-4-live.md): that is a failed line, so the fallback speaks it.
            if (!sentWords) throw new InvalidOperationException($"Gemini Live returned no audio for a {text.Length}-character line.");
        }
        finally
        {
            if (secondsIn > 0) usage.Record(Platform.UsageMeter.GeminiVoice, Model, text.Length, secondsIn);
        }
    }

    /// <summary>The sample rate in an audio part's mime type (<c>audio/pcm;rate=24000</c>), else <see cref="GeminiSampleRate"/>.</summary>
    public static int RateOf(string? mimeType)
    {
        var at = mimeType?.IndexOf("rate=", StringComparison.OrdinalIgnoreCase) ?? -1;
        if (at < 0) return GeminiSampleRate;
        var digits = new string([.. mimeType![(at + 5)..].TakeWhile(char.IsAsciiDigit)]);
        return int.TryParse(digits, out var rate) && rate is >= 8000 and <= 192000 ? rate : GeminiSampleRate;
    }

    public static string SetupMessage(string model, string voice) => new JsonObject
    {
        ["setup"] = new JsonObject
        {
            ["model"] = model.StartsWith("models/", StringComparison.Ordinal) ? model : $"models/{model}",
            ["generationConfig"] = new JsonObject
            {
                ["responseModalities"] = new JsonArray("AUDIO"),
                ["speechConfig"] = new JsonObject
                {
                    ["voiceConfig"] = new JsonObject { ["prebuiltVoiceConfig"] = new JsonObject { ["voiceName"] = voice } },
                },
            },
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = ReadAloudInstruction }) },
        },
    }.ToJsonString();

    public static string TurnMessage(string text) => new JsonObject
    {
        ["clientContent"] = new JsonObject
        {
            ["turns"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray(new JsonObject { ["text"] = text }),
            }),
            ["turnComplete"] = true,
        },
    }.ToJsonString();

    /// <summary>Word timings estimated from the text: each word's share of the characters at <see cref="MsPerChar"/>, faster or slower by <paramref name="speed"/>.</summary>
    public static IReadOnlyList<WordTiming> EstimateTimings(string text, double? speed)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var perChar = MsPerChar / (speed is > 0 ? speed.Value : 1.0);
        var list = new List<WordTiming>(words.Length);
        double at = 0;
        foreach (var w in words)
        {
            var ms = (w.Length + 1) * perChar;
            list.Add(new WordTiming(w, at, ms));
            at += ms;
        }
        return list;
    }

    /// <summary><paramref name="words"/> stretched or shrunk so they end at <paramref name="totalMs"/>.</summary>
    public static IReadOnlyList<WordTiming> Rescale(IReadOnlyList<WordTiming> words, double totalMs)
    {
        if (words.Count == 0 || totalMs <= 0) return words;
        var end = words[^1].StartMs + words[^1].DurationMs;
        if (end <= 0) return words;
        var k = totalMs / end;
        return [.. words.Select(w => new WordTiming(w.Word, w.StartMs * k, w.DurationMs * k))];
    }

    private static Task SendAsync(ClientWebSocket socket, string json, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);

    /// <summary>One whole message (Gemini sends JSON in text or binary frames), or null once the socket closes.</summary>
    private static async Task<JsonNode?> ReceiveAsync(ClientWebSocket socket, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        while (true)
        {
            var r = await socket.ReceiveAsync(chunk, ct).ConfigureAwait(false);
            if (r.MessageType == WebSocketMessageType.Close)
                return socket.CloseStatusDescription is { Length: > 0 } why ? new JsonObject { ["error"] = why } : null;
            buffer.Write(chunk, 0, r.Count);
            if (r.EndOfMessage) break;
        }
        return JsonNode.Parse(buffer.ToArray());
    }

    private static string Describe(JsonNode? node) => node?.ToJsonString() is { } s ? (s.Length > 300 ? s[..300] + "…" : s) : "the socket closed";

    /// <summary>Linear resampling of 16-bit little-endian mono PCM, carrying its position across chunks.</summary>
    public sealed class Resampler(int from, int to)
    {
        private readonly double _step = (double)from / to;
        private double _pos;          // position in the input stream, in samples, relative to _prev's index
        private short _prev;          // the last input sample of the previous chunk
        private bool _hasPrev;
        private byte? _odd;           // a half sample left over from the previous chunk

        public byte[] Convert(byte[] input)
        {
            if (_odd is { } o) { input = [o, .. input]; _odd = null; }
            if (input.Length % 2 == 1) { _odd = input[^1]; input = input[..^1]; }
            var n = input.Length / 2;
            if (n == 0) return [];
            if (from == to) return input;
            // Sample i of the joined stream: -1 is the previous chunk's last sample, 0..n-1 are this chunk's.
            short At(int i) => i < 0 ? _prev : BinaryPrimitives.ReadInt16LittleEndian(input.AsSpan(i * 2));
            if (!_hasPrev) { _prev = At(0); _hasPrev = true; _pos = 0; }
            var output = new List<byte>((int)(n / _step + 2) * 2);
            Span<byte> two = stackalloc byte[2];
            // _pos is measured from index -1 (the carried sample).
            while (_pos <= n - 1 + 1e-9)
            {
                var i = (int)Math.Floor(_pos) - 1;
                var frac = _pos - Math.Floor(_pos);
                var a = At(i);
                var b = i + 1 <= n - 1 ? At(i + 1) : a;
                var v = (short)Math.Clamp(Math.Round(a + (b - a) * frac), short.MinValue, short.MaxValue);
                BinaryPrimitives.WriteInt16LittleEndian(two, v);
                output.Add(two[0]); output.Add(two[1]);
                _pos += _step;
            }
            _prev = At(n - 1);
            _pos -= n;   // re-base onto the next chunk, whose index -1 is this chunk's last sample
            return [.. output];
        }
    }
}
