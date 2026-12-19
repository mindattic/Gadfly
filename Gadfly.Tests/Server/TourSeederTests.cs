using Gadfly.Server.Data;
using Gadfly.Server.Tours;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace Gadfly.Tests.Server;

/// <summary>The tour's throwaway database and exam (GAD-T1129).</summary>
[TestFixture]
public class TourSeederTests
{
    [Test]
    public void TourConnectionStringSwapsOnlyTheDatabase()
    {
        var tour = new SqlConnectionStringBuilder(TourSettings.TourConnectionString(GadflyDatabase.LocalDbConnectionString, "GadflyTour"));
        var real = new SqlConnectionStringBuilder(GadflyDatabase.LocalDbConnectionString);
        Assert.Multiple(() =>
        {
            Assert.That(tour.InitialCatalog, Is.EqualTo("GadflyTour"));
            Assert.That(tour.DataSource, Is.EqualTo(real.DataSource));
        });
    }

    [TestCase("Gadfly")]
    [TestCase("Scratch")]
    public void TourDatabaseMustBeItsOwn(string database) =>
        Assert.Throws<InvalidOperationException>(() => TourSettings.TourConnectionString(GadflyDatabase.LocalDbConnectionString, database));

    [Test]
    public void TourDatabaseMayNotBeTheRealOneEvenWhenNamedTour() =>
        Assert.Throws<InvalidOperationException>(() => TourSettings.TourConnectionString(
            GadflyDatabase.LocalDbConnectionString.Replace("Database=Gadfly", "Database=GadflyTour"), "GadflyTour"));

    [Test]
    public void TourModePointsTheConnectionStringAtTheTourDatabase()
    {
        var config = new ConfigurationManager();
        TourSettings.Apply(config, ["--tour"]);
        var cs = new SqlConnectionStringBuilder(config.GetConnectionString(GadflyDatabase.ConnectionStringName));
        Assert.That(cs.InitialCatalog, Is.EqualTo("GadflyTour"));
    }

    [Test]
    public void WithoutTourTheConnectionStringIsUntouched()
    {
        var config = new ConfigurationManager();
        TourSettings.Apply(config, []);
        Assert.That(config.GetConnectionString(GadflyDatabase.ConnectionStringName), Is.Null);
    }

    [Test]
    public void TourExamIsOnTheTopicFromTheTourNotes()
    {
        var a = TourSeeder.Assessment(new TourSettings { Topic = "Volcanoes", Material = "volcanoes.md" });
        Assert.Multiple(() =>
        {
            Assert.That(a.Topic, Is.EqualTo("Volcanoes"));
            Assert.That(a.MaterialFile, Is.EqualTo("volcanoes.md"));
            Assert.That(a.Objectives.Single().ConceptTitle, Is.EqualTo("Volcanoes"));
        });
    }
}
