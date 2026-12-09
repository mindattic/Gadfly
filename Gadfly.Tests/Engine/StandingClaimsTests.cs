using Gadfly.Engine;
using NUnit.Framework;

namespace Gadfly.Tests.Engine;

/// <summary>The question writer cross-examines the claims the student still stands by (GAD-T1083).</summary>
[TestFixture]
public class StandingClaimsTests
{
    [Test]
    public void Standing_LeavesOutWithdrawnClaims_AndOtherConcepts()
    {
        var ledger = new ClaimLedger();
        ledger.Add(0, "a", "plants eat sunlight", "Plants eat sunlight");
        ledger.Add(1, "b", "roots drink", "Roots drink water");
        ledger.Add(2, "a", "leaves are green", "Leaves are green");
        ledger.Retract(3, "I was wrong", "Plants eat sunlight");
        Assert.That(ledger.Standing(["a"]).Select(c => c.Quote), Is.EqualTo(new[] { "leaves are green" }));
    }

    [Test]
    public void QuestionPrompt_ListsStandingClaims_AsksPremiseOpenly_AndAllowsAHypotheticalCase()
    {
        var prompt = ExamPrompts.Question;
        Assert.That(prompt, Does.Contain("{standing_claims}"));
        Assert.That(prompt, Does.Not.Contain("ask whether they hold it"));
        Assert.That(prompt, Does.Contain("hypothetical case you invent"));
        Assert.That(prompt, Does.Contain("never reveal or hint at the answer"), "the no-teaching rule stands");
    }

    [Test]
    public void ElencticMoves_AreTheOnesThatTestAStatedClaim() =>
        Assert.That(MoveProfiles.Elenctic, Is.EquivalentTo(new[] { MoveKind.Probe, MoveKind.Counterexample, MoveKind.AssumptionTesting }));
}
