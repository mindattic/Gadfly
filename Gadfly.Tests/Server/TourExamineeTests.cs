using Gadfly.Server.Tours;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace Gadfly.Tests.Server;

/// <summary>The recorded tour's simulated examinee (GAD-T1128): settings, prompts, reply cleanup and typing pace.</summary>
[TestFixture]
public class TourExamineeTests
{
    private static IConfiguration Config(params (string Key, string Value)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(pairs.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value))).Build();

    [Test]
    public void TourIsOffUnlessSwitchedOn() => Assert.That(TourSettings.From(Config()).Enabled, Is.False);

    [Test]
    public void TourFlagAloneSwitchesItOn() => Assert.That(TourSettings.From(Config(("Gadfly:Tour", "true"))).Enabled, Is.True);

    [Test]
    public void TourSectionCarriesItsSettings()
    {
        var s = TourSettings.From(Config(("Gadfly:Tour:Enabled", "true"), ("Gadfly:Tour:Topic", "Volcanoes"), ("Gadfly:Tour:MaxTurns", "99")));
        Assert.Multiple(() =>
        {
            Assert.That(s.Enabled, Is.True);
            Assert.That(s.Topic, Is.EqualTo("Volcanoes"));
            Assert.That(s.MaxTurns, Is.EqualTo(30), "turns are capped");
        });
    }

    [Test]
    public void TourArgumentSetsTheSetting()
    {
        var config = new ConfigurationManager();
        TourSettings.Apply(config, ["--tour"]);
        Assert.That(TourSettings.From(config).Enabled, Is.True);
    }

    [Test]
    public void PicksTheFirstKeyedTrustedProvider()
    {
        Assert.That(TourExaminee.PickProvider(["deepseek", "openai", "mystery"]), Is.EqualTo("openai"));
        Assert.That(TourExaminee.PickProvider(["mystery"]), Is.Null);
    }

    [Test]
    public void UserMessageCarriesTopicHistoryAndQuestion()
    {
        var text = TourExaminee.UserMessage("Photosynthesis", "Why green?", [new TourExchange("What is it?", "Plants making food.")]);
        Assert.That(text, Does.Contain("Photosynthesis").And.Contain("Plants making food.").And.EndWith("Your answer:"));
    }

    [Test]
    public void CleanStripsLabelQuotesAndLineBreaks() =>
        Assert.That(TourExaminee.Clean("You: \"Light\nand water.\""), Is.EqualTo("Light and water."));

    [Test]
    public void TypingEndsWithTheWholeTextAndTakesTheConfiguredTime()
    {
        const string text = "Chlorophyll absorbs red and blue light.";
        var frames = TypingPace.Frames(text, 10).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(frames[^1].Shown, Is.EqualTo(text));
            Assert.That(frames.All(f => f.Shown.Length > 0), Is.True);
            Assert.That(frames.Sum(f => f.Delay.TotalSeconds), Is.EqualTo(text.Length / 10.0).Within(0.001));
        });
    }
}
