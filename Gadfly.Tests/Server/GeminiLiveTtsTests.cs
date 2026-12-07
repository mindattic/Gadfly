using Gadfly.Server.Voice;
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
}
