using Gadfly.Server.Tours;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace Gadfly.Tests.Server;

/// <summary>The recorded tour driving the exam room (GAD-T1130): who it runs for, its pauses and the root address.</summary>
[TestFixture]
public class TourRoomTests
{
    private static IConfiguration Config(params (string Key, string Value)[] pairs) =>
        new ConfigurationBuilder().AddInMemoryCollection(pairs.Select(p => new KeyValuePair<string, string?>(p.Key, p.Value))).Build();

    [Test]
    public void RunsOnlyForTheSeededStudentInTourMode()
    {
        var student = Guid.NewGuid();
        var state = new TourState { StudentId = student };
        var on = new TourSettings { Enabled = true };
        Assert.Multiple(() =>
        {
            Assert.That(on.IsTourStudent(state, student), Is.True);
            Assert.That(on.IsTourStudent(state, Guid.NewGuid()), Is.False, "another account");
            Assert.That(on.IsTourStudent(state, null), Is.False, "signed out");
            Assert.That(on.IsTourStudent(new TourState(), Guid.Empty), Is.False, "nothing seeded yet");
            Assert.That(new TourSettings().IsTourStudent(state, student), Is.False, "tour mode off");
        });
    }

    [Test]
    public void PausesAreSettingsWithinLimits()
    {
        var s = TourSettings.From(Config(("Gadfly:Tour:Enabled", "true"), ("Gadfly:Tour:ReadSeconds", "4"), ("Gadfly:Tour:PageSeconds", "500")));
        Assert.Multiple(() =>
        {
            Assert.That(s.ReadSeconds, Is.EqualTo(4));
            Assert.That(s.PageSeconds, Is.EqualTo(60), "capped");
            Assert.That(new TourSettings().PageSeconds, Is.EqualTo(6));
        });
    }

    [Test]
    public void ConsentHashFitsTheColumn() =>
        Assert.That(TourSettings.ConsentSha256, Has.Length.EqualTo(64).And.Match("^[0-9a-f]+$"));

    [Test]
    public void OnlyTheRootIsSentToTheTour()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TourSeeder.IsRootRequest("GET", new PathString("/")), Is.True);
            Assert.That(TourSeeder.IsRootRequest("GET", PathString.Empty), Is.True);
            Assert.That(TourSeeder.IsRootRequest("HEAD", new PathString("/")), Is.True);
            Assert.That(TourSeeder.IsRootRequest("POST", new PathString("/")), Is.False);
            Assert.That(TourSeeder.IsRootRequest("GET", new PathString("/tour")), Is.False);
            Assert.That(TourSeeder.IsRootRequest("GET", new PathString("/my-exams")), Is.False);
        });
    }
}
