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
        it means, what the situation is, whether they understood it, for a repeat, an example or a hint. Also QUESTION when they
        say they did not understand or did not hear the question, or ask for it again, more slowly or another way.
        ANSWER if they are answering in any way: a partial, hesitant or wrong attempt, "I don't know", thinking aloud, or a
        rhetorical question inside their own explanation.

        The examiner's question:
        {question}

        What the student said:
        {asked}
        """;

    /// <summary>
    /// True when <paramref name="text"/> may be a question to the examiner: short, and phrased as a question (a question mark, which
    /// speech recognition often drops, or a typical opening in English, Spanish or Korean), a request to have the question said
    /// again or another way (<see cref="LanguageText.AsksToRephrase"/>), or, in an utterance of at most
    /// <see cref="MaxRepairCueWords"/> words, any sign of not understanding or not hearing it (<see cref="LanguageText.HasRepairCue"/>,
    /// GAD-T1080). Cheap; <see cref="AsksExaminerAsync"/> decides. An utterance with none of these is never sent to a model.
    /// </summary>
    public static bool MayAskExaminer(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var words = LanguageText.WordCount(text);
        if (words > MaxStudentQuestionWords) return false;
        // One word with a question mark ("Pardon?", "¿Cómo?", "네?") is a question too (GAD-T1080).
        if (text.Contains('?') || text.Contains('？') || text.Contains('¿') || LanguageText.AsksToRephrase(text)) return true;
        if (words <= MaxRepairCueWords && LanguageText.HasRepairCue(text)) return true;
        return words >= 2 && AsksExaminerCue().IsMatch(text);
    }

    /// <summary>The most words an utterance may have for a loose repair cue ("I don't understand", "one more time") to send it to the check.</summary>
    public const int MaxRepairCueWords = 12;

    /// <summary>
    /// What the examiner says when the student only asked for time to think (GAD-T1080). Fixed text; the question stays open and
    /// nothing is judged.
    /// </summary>
    public static string TakeYourTime(string? language) =>
        ExamLanguage.IsKorean(language) ? "천천히 생각하세요."
        : ExamLanguage.IsSpanish(language) ? "Tómese su tiempo."
        : "Take your time.";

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
        var dialogue = Dialogue(session) + OpenTurnExchanges(session);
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
            // A drafted reply explained or reworded and asked whether that makes sense (GAD-T1047): the turn waits for the student.
            // One that only said the question again asked nothing (GAD-T1081): what follows is an answer or another question.
            var kind = RepeatsQuestion(draft, question) ? StudentExchangeKind.HandedBack : StudentExchangeKind.Explained;
            if (string.IsNullOrWhiteSpace(rubric)) return new StudentExchange(asked, draft, LeakGuardResult.Skipped, kind);
            var verdict = viaLive ? await CheckLeakLiveAsync(draft, rubric, dialogue, ct) : await CheckLeakAsync(draft, rubric, dialogue, ct);
            if (verdict == false) return new StudentExchange(asked, draft, LeakGuardResult.Safe, kind);
            return new StudentExchange(asked, HandBack(question, Language.Exam), verdict == true ? LeakGuardResult.LeakedReplaced : LeakGuardResult.UndecidedReplaced);
        }
        return new StudentExchange(asked, HandBack(question, Language.Exam), LeakGuardResult.Skipped);
    }

    /// <summary>
    /// The clarifying conversation so far on the open turn (GAD-T1047), after <see cref="Dialogue"/>'s line for its question, so a
    /// student who still doesn't understand gets the explanation another way rather than the same words again.
    /// </summary>
    private static string OpenTurnExchanges(SocraticSession session) =>
        session.OpenTurn is not { StudentQuestions.Count: > 0 } open ? ""
            : "\n" + string.Join("\n", open.StudentQuestions.SelectMany(e => new[] { $"Student: {ExamPrompts.Student(e.Asked)}", $"Examiner: {e.Reply}" }));

    /// <summary>
    /// After the student says they understand (GAD-T1047): the examiner hands the question back, unchanged. Fixed text, neutral
    /// (the examiner never praises, GAD-T1081), so it adds nothing a model could leak.
    /// </summary>
    public static string InviteAnswer(string question, string? language) =>
        ExamLanguage.IsKorean(language) ? $"그럼 질문을 다시 드릴게요. 천천히 답해 주세요. {question}"
        : ExamLanguage.IsSpanish(language) ? $"Le repito la pregunta; responda con calma: {question}"
        : $"Here is the question again, in your own time: {question}";

    /// <summary>
    /// What the examiner says when a turn has already taken its questions to the examiner and the student asks again (GAD-T1081):
    /// said aloud, where the utterance used to be judged silently as the answer.
    /// </summary>
    public static string AnswerAsBestYouCan(string? language) =>
        ExamLanguage.IsKorean(language) ? "아는 만큼 답해 주시거나, 모르겠으면 모르겠다고 말씀해 주세요."
        : ExamLanguage.IsSpanish(language) ? "Responda lo mejor que pueda, o diga que no lo sabe."
        : "Please answer as best you can, or say you don't know.";

    /// <summary>
    /// True when <paramref name="said"/> is nothing but "yes, I understand" after the examiner explained (GAD-T1047): "yes", "okay,
    /// got it", "that makes sense", "sí, entiendo", "네, 이해했어요". A reply that says anything more ("yes, it makes glucose") is
    /// an answer and is judged as one (GAD-T1081).
    /// </summary>
    public static bool SaysUnderstood(string? said)
    {
        if (string.IsNullOrWhiteSpace(said) || LanguageText.WordCount(said) > 8 || StillConfused(said)) return false;
        return UnderstoodCue().IsMatch(said) && !UnderstoodCue().Replace(said, " ").Any(char.IsLetterOrDigit);
    }

    /// <summary>
    /// True when <paramref name="said"/> is a short "I still don't understand" after the examiner explained (GAD-T1047), which is a
    /// question to the examiner however it is phrased: it is explained again another way. A bare "no" or "not sure" counts only
    /// when it is the whole reply (GAD-T1081): "no, it's the chloroplast" is an answer.
    /// </summary>
    public static bool StillConfused(string? said) =>
        !string.IsNullOrWhiteSpace(said) && LanguageText.WordCount(said) <= 12 && ConfusedCue().IsMatch(said);

    /// <summary>The fixed reply when no drafted one can be said: it adds nothing and asks the question again.</summary>
    internal static string HandBack(string question, string? language) =>
        ExamLanguage.IsKorean(language) ? $"그 부분은 제가 학생의 생각을 직접 듣고 싶은 부분이에요. 다시 여쭤볼게요. {question}"
        : ExamLanguage.IsSpanish(language) ? $"Eso es lo que quiero escuchar de su propio razonamiento. Se lo pregunto otra vez: {question}"
        : $"That is the part I'd like to hear your own thinking on. Here is the question again: {question}";

    /// <summary>
    /// True when a drafted reply only says the open question again (a repeat, or a hand-back), so it asked the student nothing new
    /// and the next "yes" or "no" is their answer (GAD-T1081).
    /// </summary>
    private static bool RepeatsQuestion(string reply, string question)
    {
        var q = Letters(question);
        return q.Length > 0 && Letters(reply).Contains(q, StringComparison.Ordinal);

        static string Letters(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    }

    [GeneratedRegex(
        @"\b(yes|yeah|yep|yup|ok|okay|sure|right|alright|all\s+right|i\s+see|got\s+it|i\s+get\s+it|i\s+understand|i\s+think\s+(so|i\s+(do|understand|get\s+it))|i\s+do|it\s+does|understood|(that|it)\s+makes\s+sense|makes\s+sense|that'?s\s+clear|clear|now|thanks|thank\s+you|s[íi]|vale|de\s+acuerdo|ya\s+entiendo|entiendo|entendido|claro|tiene\s+sentido|ya|gracias)\b"
        + @"|알겠(어요|습니다)|이해했(어요|습니다)|이해가?\s*(돼요|됐어요|됩니다)|감사합니다|고마워요|네|예|응",
        RegexOptions.IgnoreCase)]
    private static partial Regex UnderstoodCue();

    [GeneratedRegex(
        @"^\W*(no|nope|not\s+really|not\s+quite|not\s+sure|not\s+yet|todav[íi]a\s+no|a[úu]n\s+no|아니요|아니오|아뇨|아직요?)(\W+(sorry|not\s+really|lo\s+siento|죄송해요|죄송합니다))*\W*$"
        + @"|\b(don'?t|do\s+not|didn'?t|did\s+not)\s+(really\s+|quite\s+)?(understand|get\s+it|follow)\b|\bi'?m\s+(still\s+)?(confused|lost)\b|\b(doesn'?t|does\s+not)\s+make\s+sense\b"
        + @"|\b(no\s+(lo\s+)?entiendo|no\s+(lo\s+)?comprendo|sigo\s+sin\s+entender|no\s+tiene\s+sentido)\b"
        + @"|이해가?\s*(잘\s*)?(안|못)|이해\s*못|무슨\s*(말|뜻)인지\s*(잘\s*)?모르",
        RegexOptions.IgnoreCase)]
    private static partial Regex ConfusedCue();

    private static string FirstWord(string? reply) =>
        ((reply ?? "").Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "").Trim('"', '\'', '*', '.', ',', ':');

    [GeneratedRegex(
        @"^\s*(sorry|um+|uh+|so|wait|okay|ok)?[\s,]*(what\s+do\s+you\s+mean|what\s+does\s+.{1,40}\s+mean|do\s+you\s+mean|can\s+you|could\s+you|would\s+you|are\s+you\s+asking|is\s+(it|that|this)\s+(asking|about)|should\s+i|i\s+(don'?t|do\s+not)\s+(understand|get)\s+(the|your)\s+question|what\s+is\s+the\s+question)"
        + @"|^\s*(perd[óo]n[\s,]*)?(qu[ée]\s+quiere\s+decir|qu[ée]\s+significa|puede\s+(repetir|explicar|darme)|podr[íi]a\s+(repetir|explicar|darme)|no\s+entiendo\s+la\s+pregunta|se\s+refiere\s+a)"
        + @"|(무슨\s*뜻|무슨\s*의미|다시\s*말씀해|질문을\s*(잘\s*)?(모르겠|이해))",
        RegexOptions.IgnoreCase)]
    private static partial Regex AsksExaminerCue();
}
