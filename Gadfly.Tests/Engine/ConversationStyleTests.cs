using System.Runtime.CompilerServices;
using Gadfly.Engine;
using Gadfly.Socrates;
using Gadfly.Tests.Fakes;
using NUnit.Framework;
using static Gadfly.Tests.Engine.EngineKit;

namespace Gadfly.Tests.Engine;

/// <summary>The Conversation style shows the examiner the whole dialogue and the planned move as private notes (GAD-T1090).</summary>
[TestFixture]
public class ConversationStyleTests
{
    private sealed class RecordingLiveModel : ILiveTurnModel
    {
        public List<(string System, string Message, int MaxTokens, double Temperature)> Calls { get; } = [];
        public string ProviderId => "claude";
        public string Model => "claude-sonnet-5";

        public async IAsyncEnumerable<string> StreamAsync(string systemPrompt, string userMessage, int maxTokens = 300, double temperature = 0.4,
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.Yield();
            Calls.Add((systemPrompt, userMessage, maxTokens, temperature));
            yield return userMessage.Contains("LEAKS or SAFE", StringComparison.Ordinal)
                ? "SAFE"
                : "Okay, so you're saying the light ends up stored somehow. What would make that storage necessary?";
        }
    }

    private static SocraticSession LongSession()
    {
        var s = Session();
        for (var i = 0; i < 10; i++) s.AskAnswer($"c{i}", MoveKind.Probe, $"answer number {i}", minute: i);
        s.Ask("photosynthesis", MoveKind.Probe, "Why does the plant need the light?", T0.AddMinutes(20));
        s.RecordStudentQuestion(new StudentExchange("what do you mean by need?", "I mean what the plant uses it for.", LeakGuardResult.Safe));
        s.RecordAnswer(new Answer { Text = "It makes sugar with it", CompletedAt = T0.AddMinutes(21) });
        return s;
    }

    private static QuestionRequest Request(SocraticSession session) => new()
    {
        Session = session,
        Decision = new PlanDecision { ConceptId = "photosynthesis", Move = MoveKind.Probe, TargetClaimIds = [] },
        ConceptTitle = "Photosynthesis",
        Grounding = new GroundingContext("[1] Photosynthesis makes glucose.", []),
        Ledger = new ClaimLedger(),
        RubricForGuard = "- Light becomes chemical energy",
    };

    [Test]
    public void TheConversationPrompt_IsInTheSet_AndInTheKoreanAndSpanishSets()
    {
        Assert.That(ExamPrompts.Set[ExamPrompts.ConversationKey], Is.EqualTo(ExamPrompts.Conversation));
        Assert.That(ExamPrompts.Conversation, Does.Contain("Write the next turn for this move: {move}"));
        Assert.That(ExamPrompts.Conversation, Does.Contain("Conversation so far:"));
        var ko = ExamPromptLanguages.For(ExamPrompts.Set, new AttemptLanguage("ko", "ko"));
        var es = ExamPromptLanguages.For(ExamPrompts.Set, new AttemptLanguage("es", "es"));
        Assert.That(ko[ExamPrompts.ConversationKey], Does.StartWith(ExamPrompts.Conversation.TrimEnd()[..200]).And.Contain("Korean"));
        Assert.That(es[ExamPrompts.ConversationKey], Does.StartWith(ExamPrompts.Conversation.TrimEnd()[..200]).And.Contain("Spanish"));
    }

    [Test]
    public async Task TheConversationStyle_FillsTheConversationPrompt_WithTheWholeDialogue()
    {
        var live = new RecordingLiveModel();
        var gen = new QuestionGenerator(new ScriptedPanel())
        {
            LiveModel = live, Style = ExaminerTurnStyle.Conversation, ConversationTemperature = 0.8, ConversationMaxTokens = 500,
        };
        var session = LongSession();
        var q = await gen.GenerateAsync(Request(session));

        Assert.That(q, Does.EndWith("?"));
        var (system, prompt, maxTokens, temperature) = live.Calls[0];
        Assert.That(system, Is.EqualTo(QuestionGenerator.ConversationSystemPrompt));
        Assert.That((maxTokens, temperature), Is.EqualTo((500, 0.8)));
        Assert.That(prompt, Does.Contain("Examiner's notes for this turn"));
        Assert.That(prompt, Does.Contain("Write the next turn for this move: Probe"));
        // More turns than the structured style's eight, every one of them.
        Assert.That(session.Turns, Has.Count.GreaterThan(gen.DialogueTurns));
        Assert.That(prompt, Does.Contain($"Student: {ExamPrompts.Student("answer number 0")}"));
        Assert.That(prompt, Does.Contain($"Student: {ExamPrompts.Student("answer number 9")}"));
        // The clarifying exchange sits between the question and the answer, the student's words fenced.
        var asked = prompt.IndexOf("Examiner: Why does the plant need the light?", StringComparison.Ordinal);
        var clarifying = prompt.IndexOf($"Student: {ExamPrompts.Student("what do you mean by need?")}", StringComparison.Ordinal);
        var reply = prompt.IndexOf("Examiner: I mean what the plant uses it for.", StringComparison.Ordinal);
        var answered = prompt.IndexOf($"Student: {ExamPrompts.Student("It makes sugar with it")}", StringComparison.Ordinal);
        Assert.That(asked, Is.GreaterThanOrEqualTo(0));
        Assert.That(new[] { asked, clarifying, reply, answered }, Is.Ordered.And.Unique);
    }

    [Test]
    public async Task TheStructuredStyle_IsUnchanged()
    {
        var live = new RecordingLiveModel();
        var gen = new QuestionGenerator(new ScriptedPanel()) { LiveModel = live };
        Assert.That(gen.Style, Is.EqualTo(ExaminerTurnStyle.Structured));
        var session = LongSession();
        await gen.GenerateAsync(Request(session));

        var (system, prompt, maxTokens, temperature) = live.Calls[0];
        Assert.That(system, Is.EqualTo(QuestionGenerator.LiveSystemPrompt));
        Assert.That((maxTokens, temperature), Is.EqualTo((300, 0.4)));
        Assert.That(prompt, Does.Not.Contain("Examiner's notes for this turn"));
        Assert.That(prompt, Does.Not.Contain(ExamPrompts.Student("answer number 0")));
        Assert.That(prompt, Does.Not.Contain("what do you mean by need?"));
        Assert.That(gen.Dialogue(session), Is.EqualTo(string.Join("\n", session.Turns.TakeLast(gen.DialogueTurns).SelectMany(t => t.Answer is null
            ? new[] { $"Examiner: {t.Question}" }
            : new[] { $"Examiner: {t.Question}", $"Student: {ExamPrompts.Student(t.Answer.Text)}" }))));
    }

    [TestCase(null, ExaminerTurnStyle.Conversation)]
    [TestCase("", ExaminerTurnStyle.Conversation)]
    [TestCase("Conversation", ExaminerTurnStyle.Conversation)]
    [TestCase("structured", ExaminerTurnStyle.Structured)]
    [TestCase(" Structured ", ExaminerTurnStyle.Structured)]
    [TestCase("Structurd", ExaminerTurnStyle.Conversation)]
    public void TheStyleSetting_IsConversationUnlessStructured(string? configured, ExaminerTurnStyle expected) =>
        Assert.That(ExaminerSettings.Style(configured), Is.EqualTo(expected));

    [TestCase(null, ExaminerSettings.DefaultTemperature)]
    [TestCase("0.9", 0.9)]
    [TestCase("1.5", ExaminerSettings.DefaultTemperature)]
    [TestCase("warm", ExaminerSettings.DefaultTemperature)]
    public void TheTemperatureSetting_IsBetweenZeroAndOne(string? configured, double expected) =>
        Assert.That(ExaminerSettings.Temperature(configured), Is.EqualTo(expected));

    [TestCase(null, ExaminerSettings.DefaultMaxTokens)]
    [TestCase("600", 600)]
    [TestCase("50", ExaminerSettings.DefaultMaxTokens)]
    [TestCase("lots", ExaminerSettings.DefaultMaxTokens)]
    public void TheMaxTokensSetting_IsAWholeNumberInRange(string? configured, int expected) =>
        Assert.That(ExaminerSettings.MaxTokens(configured), Is.EqualTo(expected));
}
