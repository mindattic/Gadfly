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
/// PROTOTYPE (GAD-T1034): the examiner's voice from Google's Gemini 4 Live (<c>gemini-4-live</c>, the Gemini Live API, preview since
/// 2026-12-02), offered as the <see cref="VoiceTier.Gemini"/> tier beside ElevenLabs. Gemini Live is a conversational speech model, not a
/// text-to-speech endpoint, so each line is spoken by opening one Live session whose system instruction says to read the user's text
/// aloud word for word and nothing else, sending the text as one turn, and streaming the audio it answers with.
/// <para>
/// What the examiner's path needs and how it is met: audio as the library's PCM rate (Gemini sends 16-bit mono at 24 kHz; it is
/// resampled to <see cref="ElevenLabsOptions.OutputFormat"/>'s rate), and word timings for the captions and the orb's pulse, which
/// Gemini does not give: they are estimated from the text (each word's share of the characters over a speaking rate) and sent with the
/// first audio, then rescaled to the audio's real length on the last chunk. Fixed lines (<c>cacheable</c>) are kept in memory per voice
/// and text. Mock voice mode never opens a socket: it returns silence with the same estimated timings.
/// </para>
/// <para>
/// Configuration: the key is <c>MindAttic:Vault:LLM:gemini:apiKey</c> (Vault); <c>Gadfly:Voice:Gemini:Model</c> (default
/// <c>gemini-4-live</c>), <c>Gadfly:Voice:Gemini:Voice</c> (a preset voice name, default <c>Kore</c>) and <c>Gadfly:Voice:Gemini:Endpoint</c>
/// override the defaults.
/// </para>
/// </summary>
public sealed class GeminiLiveTts(IConfiguration config, VoiceSettings settings, ILogger<GeminiLiveTts> log)
{
    public const string DefaultModel = "gemini-4-live";
    public const string DefaultVoice = "Kore";
    public const int GeminiSampleRate = 24000;
    public const string DefaultEndpoint =
        "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";

    /// <summary>Milliseconds per character at the examiner's normal pace (about 15 characters a second), for the estimated timings.</summary>
    internal const double MsPerChar = 66;

    internal const string ReadAloudInstruction =
        "You are a text-to-speech voice for a spoken oral exam. Read the user's message aloud exactly as written, word for word, "
        + "in a calm, clear, warm examiner's voice. Do not answer it, comment on it, add, drop or change any word, or say anything else.";

    private readonly ConcurrentDictionary<(string Voice, double? Speed, string Text), SpeechChunk> _cache = new();

    public string Model => config["Gadfly:Voice:Gemini:Model"] is { Length: > 0 } m ? m : DefaultModel;
    public string Voice => config["Gadfly:Voice:Gemini:Voice"] is { Length: > 0 } v ? v : DefaultVoice;
    private string Endpoint => config["Gadfly:Voice:Gemini:Endpoint"] is { Length: > 0 } e ? e : DefaultEndpoint;
    private string? ApiKey => config["MindAttic:Vault:LLM:gemini:apiKey"] is { Length: > 0 } k ? k : null;

    /// <summary>Whether <paramref name="modelId"/> is a Gemini voice model (the <see cref="VoiceTier.Gemini"/> tier's), not an ElevenLabs one.</summary>
    public static bool IsGeminiModel(string? modelId) => modelId?.StartsWith("gemini-", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Speaks <paramref name="text"/> as PCM at <paramref name="sampleRate"/> Hz, with estimated word timings.</summary>
    public async IAsyncEnumerable<SpeechChunk> StreamAsync(string text, int sampleRate, double? speed, bool cacheable,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var key = (Voice, speed, text);
        if (cacheable && _cache.TryGetValue(key, out var hit))
        {
            yield return hit;
            yield break;
        }

        var estimate = EstimateTimings(text, speed);
        if (settings.Mode == VoiceMode.Mock)
        {
            var ms = estimate.Count == 0 ? 0 : estimate[^1].StartMs + estimate[^1].DurationMs;
            var silence = new SpeechChunk(new byte[(int)(ms * sampleRate / 1000) * 2], estimate);
            if (cacheable) _cache[key] = silence;
            yield return silence;
            yield break;
        }

        var apiKey = ApiKey ?? throw new InvalidOperationException(
            "The Gemini voice tier needs MindAttic:Vault:LLM:gemini:apiKey in Vault; it is not configured.");
        var all = cacheable ? new MemoryStream() : null;
        var sentWords = false;
        long samplesOut = 0;
        var resampler = new Resampler(GeminiSampleRate, sampleRate);

        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        await socket.ConnectAsync(new Uri($"{Endpoint}?key={Uri.EscapeDataString(apiKey)}"), ct).ConfigureAwait(false);
        await SendAsync(socket, SetupMessage(Model, Voice), ct).ConfigureAwait(false);
        var setup = await ReceiveAsync(socket, ct).ConfigureAwait(false);
        if (setup?["setupComplete"] is null)
            throw new InvalidOperationException($"Gemini Live refused the session: {Describe(setup)}");
        await SendAsync(socket, TurnMessage(text), ct).ConfigureAwait(false);

        while (true)
        {
            var message = await ReceiveAsync(socket, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Gemini Live closed the session before the line was spoken.");
            if (message["error"] is { } error) throw new InvalidOperationException($"Gemini Live: {error.ToJsonString()}");
            var content = message["serverContent"];
            if (content is null) continue;
            foreach (var part in content["modelTurn"]?["parts"]?.AsArray() ?? [])
            {
                if (part?["inlineData"]?["data"]?.GetValue<string>() is not { Length: > 0 } data) continue;
                var pcm = resampler.Convert(Convert.FromBase64String(data));
                if (pcm.Length == 0) continue;
                samplesOut += pcm.Length / 2;
                all?.Write(pcm);
                yield return new SpeechChunk(pcm, sentWords ? [] : estimate);
                sentWords = true;
            }
            if (content["turnComplete"]?.GetValue<bool>() == true || content["generationComplete"]?.GetValue<bool>() == true) break;
        }
        try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).ConfigureAwait(false); }
        catch (WebSocketException) { }

        var actualMs = samplesOut * 1000.0 / sampleRate;
        if (!sentWords) log.LogWarning("Gemini Live returned no audio for a {Chars}-character line.", text.Length);
        if (all is not null && samplesOut > 0)
            _cache[key] = new SpeechChunk(all.ToArray(), Rescale(estimate, actualMs));
    }

    internal static string SetupMessage(string model, string voice) => new JsonObject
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

    internal static string TurnMessage(string text) => new JsonObject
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
    internal static IReadOnlyList<WordTiming> EstimateTimings(string text, double? speed)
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
    internal static IReadOnlyList<WordTiming> Rescale(IReadOnlyList<WordTiming> words, double totalMs)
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
    internal sealed class Resampler(int from, int to)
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
