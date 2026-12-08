# Spanish tester validation (GAD-T614)

Spanish was built without a native speaker (GAD-T596). Its recognition, examiner voice, lip-sync, question wording and
grading are unvalidated, and every Spanish attempt is held for a person. This page is the protocol for the session that
validates it. **Status: not run.** No tester has been available and no results exist; every table below is blank on
purpose. Fill them in from a real session only.

## What it waits on

| Needed | Why |
|---|---|
| A native Spanish-speaking tester (ideally two people who can also mark, see step 4) | Nobody on the project can judge Spanish wording, accent or recognition errors. |
| The owner's OK for live spend | Recognition, the examiner's voice and the grading panel only mean something with the real providers. Mock mode (`Gadfly:AiMode=mock`) proves the screens work and nothing else: mock grades never accept a panel. |
| A switch to lift the hold (GAD-T1058) | Today the hold is unconditional in code, see "Lifting the hold". |

## 1. Set-up (no spend)

- An exam that is interpretive by nature, offered in Spanish, with its Spanish texts read and approved by the tester, not
  left as a machine draft ([Exams in other languages](guides/exams-in-other-languages.md)).
- On **Grading > Panel calibration**, open the exam and tick **Double marking** and **Human-only until calibrated**
  (docs/PILOT.md, "After the pilot").
- The tester signs in as a student, sets Spanish as a spoken and primary language, and does the get-ready page in Spanish
  including the voice reading ("El veloz murciélago hindú comía feliz cardillo y kiwi.").
- Note the tester's country or variety of Spanish, browser, microphone and whether a headset is used.

## 2. Practice, then real exams (live spend)

One practice interview, then real attempts. The tester should answer as a student would, and on purpose vary the quality:
some strong answers, some partial, some wrong, some "no lo sé", so the levels spread (a calibration with no spread in the
levels cannot be evaluated).

Record per attempt:

| Attempt | Date | Practice or real | Exam | Objectives answered | Notes |
|---|---|---|---|---|---|
| | | | | | |

## 3. What the tester judges

Score each row 1 (unusable) to 5 (as good as a human examiner), with examples. Anything at 3 or below becomes a ticket.

| Area | What to check | Score | Examples |
|---|---|---|---|
| Recognition | Words heard wrongly; accents, ñ and names; answers cut off early or left waiting; the on-screen text of the answer against what was said | | |
| Voice | Accent and naturalness (the default is a premade voice, not a native Spanish one; `Gadfly:Voice:VoiceIds:es` is where a native voice goes, docs/VOICE.md); pace; numbers, dates and abbreviations read aloud; the short acknowledgements and fillers | | |
| Lip-sync | Mouth shapes against Spanish vowels and against b/v, ll, rr, ñ (`lipsync-es.js`); timing drift on long questions | | |
| Questions | Neutral Latin American Spanish, *usted* throughout, opening ¿ and ¡, no gendered wording about the student; one question per turn; follow-ups that pick up the student's own words; the fallback, clarification and word-check questions | | |
| Understanding | "No lo sé" and its variants taken as not knowing; an unfinished answer not taken as finished; a student's own question answered without giving the answer away | | |
| Student pages | Get-ready, exam room, refusals, report, inbox and emails read as written by a Spanish speaker (glossary: docs/LOCALIZATION.md, "Spanish") | | |
| Grading | The AI's level and its written reasons against the tester's own reading of each answer; reasons quote the Spanish answer correctly; no penalty for accent, variety or grammar that does not bear on the objective | | |

## 4. The double-marked calibration set

The calibration rules are the same ones English uses (`CalibrationThresholds`, docs/PILOT.md):

- at least **30** double-marked answers (one answer = one objective of one attempt). A smaller set is recorded as failing,
  so "small" here means 30, about six attempts of a five-objective exam;
- two markers who read Spanish, each marking **blind** and independently from **Second marking**: no AI grade, no other
  marker's level, no student identity. One of them may be the tester only for attempts the tester did not give;
  marking one's own answers is not blind. With a single Spanish reader there is no human-human baseline and the set cannot
  be evaluated;
- they mark the Spanish original against the rubric. The machine translation is an aid, never the record.

Then **Grading > Panel calibration** shows the figures and **Record as this exam's calibration** saves them:

| Figure | Rule | Spanish result | English result on the same exam |
|---|---|---|---|
| Double-marked answers | at least 30 | | |
| Human-human QWK | reported | | |
| Panel-human QWK (the weaker of the two markers) | at least .70 | | |
| Below human-human QWK by | at most .10 | | |
| SMD (positive = panel more lenient) | absolute value under .15 | | |
| Accepted | all rules hold | | |

"Agreement matches English" means: the Spanish set is accepted under these rules, and its panel-human QWK is no more than
.10 below the English one on the same exam with the same panel and grading prompts. If there is no English calibration of
that exam to compare with, record the Spanish figures and stop: there is nothing to match.

Also read the fairness views grouped by exam language (**Analytics**), with the usual limit that a group under five
students shows no figures.

## Lifting the hold

Every non-English attempt is held for a person in three places, none of which reads a calibration:

- `SessionOrchestrator.FlagCrossLingual` marks the attempt **Needs instructor review**;
- `AiObjectiveGrader` adds the `cross-lingual-uncalibrated` flag to each objective grade;
- `SourceExamRunner` sets `PanelAnswerJudge.CrossLingualReview`, so every judged answer needs human review.

So an accepted Spanish calibration changes what graders are told about the panel but does not release Spanish attempts.
Lifting the hold needs a code change (GAD-T1058): release an exam's attempts in a language only while that exam has an
accepted, unexpired calibration made from answers in that language, and keep the hold everywhere else, Korean included.
Do not lift it by configuration, by hand, or on mock grades. A human still approves every grade before it is published;
lifting the hold removes the automatic review flag, nothing more.

## Decision record

| Date | Tester and markers | Calibration accepted | Matches English | Hold lifted | By |
|---|---|---|---|---|---|
| | | | | | |
