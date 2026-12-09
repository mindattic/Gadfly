namespace Gadfly.Engine;

/// <summary>
/// The examiner's move for one turn: what kind of question it is asking and why.
/// The planner picks one per turn; the question generator writes the question for it.
/// See docs/SOCRATIC_PLATFORM.md, "The Socratic engine".
/// </summary>
public enum MoveKind
{
    /// <summary>"What do you think about X, and why?" Opens a concept on the student's own position (GAD-T1031).</summary>
    Elicit,
    /// <summary>Pins down a vague or ambiguous term the student just used.</summary>
    Clarify,
    /// <summary>"Why does that follow?" / "What would happen if…" Tests the reasoning behind a claim.</summary>
    Probe,
    /// <summary>Offers a case that breaks the student's definition or rule.</summary>
    Counterexample,
    /// <summary>Confronts the student with two of their own claims that conflict (the elenchus).</summary>
    Contradiction,
    /// <summary>A new situation that needs the concept rather than its definition.</summary>
    Apply,
    /// <summary>Connects two concepts.</summary>
    Synthesize,
    /// <summary>Ends the current concept: mastery shown, aporia reached, or its budget spent.</summary>
    Close,
    // Strategies B, D, G and H of the master plan (Part 2.3), and Learning Mode's assistance moves (Part 3.2).
    // Appended so the numeric values of the older moves never change; transcripts store names anyway.
    /// <summary>"What causes this outcome?" Tests cause-and-effect understanding (strategy B).</summary>
    CausalReasoning,
    /// <summary>Changes one relevant condition and asks what changes and why (strategy D).</summary>
    ScenarioVariation,
    /// <summary>"What must be true for your explanation to hold?" (strategy G).</summary>
    AssumptionTesting,
    /// <summary>Reconstruct the explanation in their own reasoning, without the textbook wording (strategy H).</summary>
    IndependentExplanation,
    /// <summary>Learning Mode only: a hint, then the student tries again. Everything after it is assisted evidence.</summary>
    Hint,
    /// <summary>Learning Mode only: a short guided explanation, then a reassessment question. Assisted evidence.</summary>
    GuidedExplanation,
    /// <summary>
    /// The elenchus's second step (GAD-T959): a general principle the student's own claims rely on, put to them to accept or
    /// reject in their own words. What they state enters the ledger as their claim, so a conflict with an earlier claim is confronted.
    /// </summary>
    Premise,
}

/// <summary>Why a session (or one concept within it) ended.</summary>
public enum EndReason
{
    /// <summary>Still running.</summary>
    None,
    /// <summary>Every objective closed with sufficient evidence at conceptual understanding or above: the student's positions were tested and held (GAD-T1082).</summary>
    Mastery,
    /// <summary>Every line of inquiry closed in aporia: an honest "I don't know", twice, the second after a return to the student's own last claim (GAD-T1082).</summary>
    Aporia,
    /// <summary>The session's time budget ran out.</summary>
    TimeUp,
    /// <summary>A safety net cut the questioning off, not its outcome (GAD-T1082): the session's question limit, or an objective closed inconclusive by its own.</summary>
    TurnLimit,
    /// <summary>The student or the host ended the session early.</summary>
    Abandoned,
    /// <summary>The session stopped on an unrecoverable error.</summary>
    Failed,
    /// <summary>Every learning objective closed: sufficient evidence, or an explicit inconclusive result (GAD-T89).</summary>
    EvidenceComplete,
    /// <summary>The session started under an older prompt set than this build runs, so it cannot resume; it is not a used attempt (GAD-T235).</summary>
    PromptSetChanged,
}
