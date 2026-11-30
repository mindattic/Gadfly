using System.Text.RegularExpressions;
using Gadfly.Socrates;
using MindAttic.Legion;

namespace Gadfly.Engine;

/// <summary>
/// A student's question to the examiner (GAD-T961): a spoken "what do you mean by that?" used to be judged as the answer. It is
/// now recognised, answered from the question and conversation only, through the same fail-closed leak guard, and the question
/// stays open.
/// </summary>
public sealed partial class QuestionGenerator
{
    public const string AsksExaminer = "QUESTION", Answers = "ANSWER";

    /// <summary>The most words an utterance may have and still be taken for a question to the examiner rather than an answer.</summary>
    public const int MaxStudentQuestionWords = 40;

    /// <summary>The one-word check, after <see cref="MayAskExaminer"/> found a question-like utterance.</summary>
    public const string StudentQuestionCheck = """
        In a spoken oral exam the examiner asked a question and the student replied. Reply with exactly one word:
        QUESTION if the student is asking the examiner something instead of answering: what the question means, what a word in
        it means, what the situation is, whether they understood it, for a repeat, an example or a hint.
        ANSWER if they are answering in any way: a partial, hesitant or wrong attempt, "I don't know", thinking aloud, or a
        rhetorical question inside their own explanation.

        The examiner's question:
        {question}

        What the student said:
        {asked}
        """;

    /// <summary>
    /// True when <paramref name="text"/> may be a question to the examiner: short, and phrased as a question (a question mark, which
    /// speech recognition often drops, or a typical opening in English, Spanish or Korean). Cheap; <see cref="AsksExaminerAsync"/> decides.
    /// </summary>
    public static bool MayAskExaminer(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var words = LanguageText.WordCount(text);
        if (words < 2 || words > MaxStudentQuestionWords) return false;
        return text.Contains('?') || text.Contains('？') || text.Contains('¿') || AsksExaminerCue().IsMatch(text);
    }

    /// <summary>
    /// True when the student asked the examiner something instead of answering <paramref name="question"/>. Only an utterance that
    /// <see cref="MayAskExaminer"/> is checked by a model; anything undecided is taken as an answer, as before (GAD-T961).
    /// </summary>
    public async Task<bool> AsksExaminerAsync(string question, string said, CancellationToken ct = default)
    {
        if (!MayAskExaminer(said)) return false;
        var prompt = ExamPrompts.Fill(StudentQuestionCheck, new Dictionary<string, string?>
        {
            ["question"] = question,
            ["asked"] = ExamPrompts.Student(said),
        }) + "\n\n" + ExamPrompts.StudentTextRule;
        if (LiveModel is { } live)
        {
            try
            {
                var reply = await live.CompleteAsync("Reply with exactly one word: QUESTION or ANSWER.", prompt, maxTokens: 5, temperature: 0, ct: ct);
                return string.Equals(FirstWord(reply), AsksExaminer, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { }
        }
        var d = await panel.DecideAsync(prompt, [AsksExaminer, Answers], "", ct);
        return string.Equals(d.Choice, AsksExaminer, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The examiner's reply to a student's question about the open <paramref name="question"/> (the StudentQuestion prompt), through
    /// the leak guard. When no reply is usable or safe, a fixed reply that only hands the question back is used (fail closed).
    /// </summary>
    public async Task<StudentExchange> AnswerStudentAsync(string question, string asked, string rubric, SocraticSession session, CancellationToken ct = default)
    {
        var dialogue = Dialogue(session);
        var prompt = ExamPrompts.Fill(_prompts[ExamPrompts.StudentQuestionKey], new Dictionary<string, string?>
        {
            ["rubric"] = string.IsNullOrWhiteSpace(rubric) ? "(none)" : rubric,
            ["question"] = question,
            ["asked"] = ExamPrompts.Student(asked),
            ["dialogue"] = dialogue.Length == 0 ? "(none)" : dialogue,
        });
        string draft;
        bool viaLive;
        if (LiveModel is { } live && await LiveDraftAsync(live, prompt, ct) is { Failed: false } drafted)
        {
            draft = Clean(drafted.Text);
            viaLive = true;
        }
        else
        {
            draft = Clean(PanelText(await panel.AskAsync(prompt, "", Quorum.Plurality, ct)));
            viaLive = false;
        }
        var words = LanguageText.WordCount(draft);
        if (words >= 3 && words <= 80 && !draft.Contains("the student", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(rubric)) return new StudentExchange(asked, draft, LeakGuardResult.Skipped);
            var verdict = viaLive ? await CheckLeakLiveAsync(draft, rubric, dialogue, ct) : await CheckLeakAsync(draft, rubric, dialogue, ct);
            if (verdict == false) return new StudentExchange(asked, draft, LeakGuardResult.Safe);
            return new StudentExchange(asked, HandBack(question, Language.Exam), verdict == true ? LeakGuardResult.LeakedReplaced : LeakGuardResult.UndecidedReplaced);
        }
        return new StudentExchange(asked, HandBack(question, Language.Exam), LeakGuardResult.Skipped);
    }

    /// <summary>The fixed reply when no drafted one can be said: it adds nothing and asks the question again.</summary>
    internal static string HandBack(string question, string? language) =>
        ExamLanguage.IsKorean(language) ? $"좋은 질문이에요. 그 부분은 바로 제가 학생의 생각을 듣고 싶은 부분이에요. 다시 여쭤볼게요. {question}"
        : ExamLanguage.IsSpanish(language) ? $"Es una pregunta justa. Eso es justamente lo que quiero escuchar de su propio razonamiento. Se lo pregunto otra vez: {question}"
        : $"That's a fair thing to ask. It's exactly the part I'd like to hear your own thinking on. Here's the question again: {question}";

    private static string FirstWord(string? reply) =>
        ((reply ?? "").Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "").Trim('"', '\'', '*', '.', ',', ':');

    [GeneratedRegex(
        @"^\s*(sorry|um+|uh+|so|wait|okay|ok)?[\s,]*(what\s+do\s+you\s+mean|what\s+does\s+.{1,40}\s+mean|do\s+you\s+mean|can\s+you|could\s+you|would\s+you|are\s+you\s+asking|is\s+(it|that|this)\s+(asking|about)|should\s+i|i\s+(don'?t|do\s+not)\s+(understand|get)\s+(the|your)\s+question|what\s+is\s+the\s+question)"
        + @"|^\s*(perd[óo]n[\s,]*)?(qu[ée]\s+quiere\s+decir|qu[ée]\s+significa|puede\s+(repetir|explicar|darme)|podr[íi]a\s+(repetir|explicar|darme)|no\s+entiendo\s+la\s+pregunta|se\s+refiere\s+a)"
        + @"|(무슨\s*뜻|무슨\s*의미|다시\s*말씀해|질문을\s*(잘\s*)?(모르겠|이해))",
        RegexOptions.IgnoreCase)]
    private static partial Regex AsksExaminerCue();
}
