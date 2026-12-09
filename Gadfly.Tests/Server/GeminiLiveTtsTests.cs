using Gadfly.Engine;
using Gadfly.Server.Data;
using Gadfly.Server.Platform;
using Gadfly.Server.Voice;
using Gadfly.Tests.Fakes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Gadfly.Tests.Server;

/// <summary>GAD-T1034 (prototype): the Gemini 4 Live examiner voice tier.</summary>
[TestFixture]
public class GeminiLiveTtsTests
{
    [Test]
    public void The_gemini_tier_routes_to_the_gemini_client()
    {
        Assert.That(VoiceTier.Find("gemini"), Is.SameAs(VoiceTier.Gemini));
        Assert.That(GeminiLiveTts.IsGeminiModel(VoiceTier.Gemini.ModelId), Is.True);
        Assert.That(GeminiLiveTts.IsGeminiModel(VoiceTier.Fast.ModelId), Is.False);
    }

    [Test]
    public void Setup_asks_for_audio_in_the_chosen_voice_and_a_verbatim_reading()
    {
        var setup = GeminiLiveTts.SetupMessage("gemini-4-live", "Kore");
        Assert.That(setup, Does.Contain("\"models/gemini-4-live\"").And.Contain("\"AUDIO\"").And.Contain("\"Kore\"").And.Contain("word for word"));
        Assert.That(GeminiLiveTts.TurnMessage("Why?"), Does.Contain("\"turnComplete\":true"));
    }

    [Test]
    public void Estimated_timings_cover_every_word_in_order_and_rescale_to_the_real_length()
    {
        var words = GeminiLiveTts.EstimateTimings("You said it was mostly money.", null);
        Assert.That(words.Select(w => w.Word), Is.EqualTo(new[] { "You", "said", "it", "was", "mostly", "money." }));
        Assert.That(words.Zip(words.Skip(1)).All(p => p.Second.StartMs >= p.First.StartMs + p.First.DurationMs - 1e-6), Is.True);
        var scaled = GeminiLiveTts.Rescale(words, 3000);
        Assert.That(scaled[^1].StartMs + scaled[^1].DurationMs, Is.EqualTo(3000).Within(0.01));
    }

    [Test]
    public void The_resampler_keeps_the_duration_across_chunks_and_odd_bytes()
    {
        var r = new GeminiLiveTts.Resampler(24000, 22050);
        var input = new byte[24000 * 2];   // one second at 24 kHz
        var total = 0;
        for (var i = 0; i < input.Length; i += 4801) total += r.Convert(input[i..Math.Min(i + 4801, input.Length)]).Length;
        Assert.That(total % 2, Is.Zero);
        Assert.That(total / 2, Is.EqualTo(22050).Within(3));
    }

    // ------------------------------------------------------------------------------------------ GAD-T1086: gating, breaker, price

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static VoiceSettings Settings(bool development, params (string Key, string Value)[] values) =>
        VoiceSettings.From(Config(values), development, null);

    [Test]
    public void The_gemini_tier_is_offered_only_where_it_is_turned_on_and_has_its_key()
    {
        var off = Settings(true);
        Assert.That(off.GeminiAvailable, Is.False, "opt-in: off by default");
        Assert.That(VoiceTier.Offered(off).Select(t => t.Id), Is.EqualTo(new[] { "fast", "quality" }), "the ElevenLabs tiers as before");
        Assert.That(VoiceTier.Offered(Settings(true, ("Gadfly:Voice:Gemini:Enabled", "true"))).Select(t => t.Id),
            Is.EqualTo(new[] { "fast", "quality", "gemini" }), "mock mode needs no key");
        var liveNoKey = Settings(false, ("Gadfly:Voice:Mode", "live"), ("Gadfly:Voice:Gemini:Enabled", "true"));
        Assert.That(liveNoKey.GeminiAvailable, Is.False, "turned on but no key");
        var live = Settings(false, ("Gadfly:Voice:Mode", "live"), ("Gadfly:Voice:Gemini:Enabled", "true"), (GeminiLiveTts.ApiKeySetting, "k"));
        Assert.That(live.GeminiAvailable, Is.True);
        Assert.That(Settings(false, ("Gadfly:Voice:Mode", "live"), (GeminiLiveTts.ApiKeySetting, "k")).GeminiAvailable, Is.False, "a key alone is not consent");
    }

    [Test]
    public void A_session_on_an_unoffered_gemini_tier_falls_back_instead_of_throwing()
    {
        var english = new SessionSpeech(ExamLanguage.English, ExamLanguage.English) { VoiceTier = VoiceTier.GeminiId };
        Assert.That(ExaminerTts.Choose(english, Settings(true), "eleven_flash_v2_5", null), Is.Null, "the library's voice");
        Assert.That(ExaminerTts.Choose(english, Settings(true, ("Gadfly:Voice:Gemini:Enabled", "true")), "eleven_flash_v2_5", null),
            Is.EqualTo(new ExaminerTts.Profile(GeminiLiveTts.DefaultModel, null)));
    }

    [Test]
    public void Three_failures_in_a_row_take_the_tier_down_for_five_minutes_and_a_spoken_line_brings_it_back()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        var settings = Settings(true, ("Gadfly:Voice:Gemini:Enabled", "true"));
        var tts = new GeminiLiveTts(Config(), settings, new SpeechUsage(null!, null!, settings, NullLogger<SpeechUsage>.Instance), clock,
            NullLogger<GeminiLiveTts>.Instance);
        tts.ReportFailure(new TimeoutException("one"));
        tts.ReportFailure(new TimeoutException("two"));
        Assert.That(tts.IsDown, Is.False);
        tts.ReportSuccess();
        tts.ReportFailure(new TimeoutException("one"));
        tts.ReportFailure(new TimeoutException("two"));
        Assert.That(tts.IsDown, Is.False, "a spoken line starts the count over");
        tts.ReportFailure(new TimeoutException("three"));
        Assert.That(tts.IsDown, Is.True);
        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.That(tts.IsDown, Is.True);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.That(tts.IsDown, Is.False, "tried again after five minutes");
        tts.ReportFailure(new TimeoutException("still"));
        Assert.That(tts.IsDown, Is.True, "a failed retry keeps it down");
        tts.ReportSuccess();
        Assert.That(tts.IsDown, Is.False);
    }

    [Test]
    public void The_audio_rate_is_read_from_the_mime_type()
    {
        Assert.That(GeminiLiveTts.RateOf("audio/pcm;rate=16000"), Is.EqualTo(16000));
        Assert.That(GeminiLiveTts.RateOf("audio/pcm"), Is.EqualTo(GeminiLiveTts.GeminiSampleRate));
        Assert.That(GeminiLiveTts.RateOf(null), Is.EqualTo(GeminiLiveTts.GeminiSampleRate));
    }

    [Test]
    public void A_spoken_line_is_a_text_to_speech_usage_row_priced_by_audio_minutes_or_characters()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 8, 9, 0, 0, TimeSpan.Zero));
        var org = Guid.NewGuid();
        var session = Guid.NewGuid();
        var meter = new UsageMeter(Config(), clock);
        var gemini = meter.SpeechEntry(org, session, UsageMeter.GeminiVoice, "gemini-4-live", 90, 60);
        Assert.That(gemini.Kind, Is.EqualTo(UsageKind.TextToSpeech));
        Assert.That((gemini.OrganizationId, gemini.SessionId), Is.EqualTo((org, (Guid?)session)));
        Assert.That(gemini.CostUsd, Is.EqualTo(0.018m), "a minute of audio at the audio-out rate, not the panel's text rate");
        Assert.That(meter.SpeechEntry(org, session, UsageMeter.ElevenLabs, "eleven_flash_v2_5", 4500, 0).CostUsd, Is.EqualTo(0.18m));
        var priced = new UsageMeter(Config(("Gadfly:Prices:gemini-voice:PerMinute", "0.03"),
            ("Gadfly:Prices:elevenlabs:eleven_multilingual_v2:PerThousandCharacters", "0.1")), clock);
        Assert.That(priced.SpeechEntry(org, null, UsageMeter.GeminiVoice, "gemini-4-live", 0, 30).CostUsd, Is.EqualTo(0.015m));
        Assert.That(priced.SpeechEntry(org, null, UsageMeter.ElevenLabs, "eleven_multilingual_v2", 1000, 0).CostUsd, Is.EqualTo(0.1m));
        Assert.That(priced.SpeechEntry(org, null, UsageMeter.ElevenLabs, "eleven_flash_v2_5", 1000, 0).CostUsd, Is.EqualTo(0.04m));
    }
}
