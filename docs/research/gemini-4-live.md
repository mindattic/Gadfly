# Research note: Gemini 4 Live as the examiner's voice

Prepared 2026-12-07 for Gadfly (GAD-T1034). The question: should Google's Gemini 4 Live (`gemini-4-live`, on the Gemini
Live API since 2026-12-02) replace ElevenLabs as the examiner's voice, given the news reports that it is about three
times cheaper than ElevenLabs Realtime? This is a desk review of Google's pricing page and Live API guide (both opened
on 2026-12-07), checked against the prototype already in the code (`GeminiLiveTts`, the `gemini` voice tier, commits
`1a5b315` and `ca85647`) and against `docs/VOICE.md` and [speech-to-speech.md](speech-to-speech.md). No paid API was
called for this note. ElevenLabs prices are the ones recorded in `speech-to-speech.md` on 2026-11-22 and were not
rechecked.

## Recommendation

**Keep ElevenLabs as the default examiner voice. Keep Gemini 4 Live as the opt-in preview tier it already is, and do
not make it the default until three gaps are closed.** The decision for the owner is whether the saving below is worth
closing them.

1. **The "three times cheaper" figure does not apply to Gadfly.** It compares Gemini 4 Live's combined rate ($0.005 a
   minute of audio in plus $0.018 a minute of audio out, $0.023) with ElevenLabs Realtime at $0.08 a connected minute.
   Gadfly does not use ElevenLabs Realtime. It uses Flash text-to-speech, billed per character, and only while the
   examiner is speaking. On Gadfly's own usage the examiner's voice costs about half as much on Gemini, and the saving
   is about 9 cents per 20-minute exam (see "Cost").
2. **Gemini 4 Live is a conversational model, not a text-to-speech endpoint, and nothing guarantees it reads our text
   word for word.** The prototype asks it to in the system instruction. Google's guide gives no verbatim guarantee, and
   proactive audio cannot be turned off on this model, so it may also decide to say nothing. An examiner that rewords,
   answers or skips an approved question breaks the rule that the server is the only source of what the examiner says
   (M3, D10 in `speech-to-speech.md`). Today the prototype would not notice a reworded line; it only logs a line that
   produced no audio.
3. **It has no speed setting.** The Slower/Faster control and the slower pace for second-language speakers
   (`docs/VOICE.md`, GAD-T555, GAD-T873) do nothing to the audio on this tier; they only stretch the estimated captions.
4. **It gives no word timings.** Captions and the orb's pulse follow an estimate from the text. For a streamed question
   the estimate is never corrected to the audio's real length (only cached fixed lines are), so captions can drift from
   the voice on long lines.

Nothing in the price or the guide changes the conclusion of `speech-to-speech.md`: Gemini Live should not run the
conversation itself. This note is only about using it to speak text the server has already approved.

## What was checked

| Claim | Finding | Source and level |
|---|---|---|
| `gemini-4-live` exists on the Live API | Yes, listed as "Gemini 4 Live" in the Live API guide's model table | Google Live API guide, opened |
| Released 2026-12-02 as a preview | Date repeated by several third-party pages; Google's pricing page does not label the model a preview | Search results only, not opened |
| Price | Text in $0.75, audio in $3.00 ($0.005/min), audio out $12.00 ($0.018/min), text out $4.50, per million tokens, paid tier | Google pricing page, opened |
| Cheaper than Gemini 3.8 Live | No: the same rates as `gemini-3.8-live` | Google pricing page, opened |
| About $0.023 a minute | Matches audio in plus audio out for a two-way conversation, not for speaking text | Derived from the pricing page |
| 0.39 s time to first audio | Not found in Google's pages. The prototype measured 0.7 s for one line locally, including connection and setup | `docs/VOICE.md`; one measurement |
| 2,000+ preset voices | Yes; custom replicated voices only on Tier 3 projects | Google Live API guide, opened |
| Audio format | Raw 16-bit little-endian PCM at 24 kHz (the prototype resamples it) | Google Live API guide, opened |
| Word timings | None documented. Output transcription exists, as text without timing | Google Live API guide, opened |
| Speaking rate | No setting documented | Google Live API guide, opened |
| Proactive audio | Always on for Gemini 4 Live; setting it to false is an error | Google Live API guide, opened |
| Verbatim reading | No guarantee stated | Google Live API guide, opened |
| Session limit | 15 minutes for an audio-only session; the prototype opens one short session per line, so this does not bind | Google Live API guide, opened |
| Paid-tier data used to improve Google's products | No | Google pricing page, opened |
| EU processing region | Not checked | Open |
| Korean and Spanish quality | Not checked. `VoiceTier.Speaks` trusts any model outside its table, so the tier is offered for every exam language | Open |
| Sounds "three times better" | No source says so; the reports are about price | Ticket note, 2026-12-07 |

## Cost

The assumptions are the ones in `speech-to-speech.md`: a 20-minute exam, the examiner speaking about 5 minutes (about
4,500 characters), the microphone open about 12 minutes.

| Per 20-minute exam | ElevenLabs today | Gemini 4 Live tier |
|---|---|---|
| Examiner's voice | 4,500 characters at $0.04 per 1,000 = $0.18 | 5 minutes at $0.018 = $0.09, plus under 1 cent of text input |
| Speech recognition (Scribe, unchanged) | $0.044 | $0.044 |
| Speech total | about $0.22 | about $0.13 |

So the voice itself costs about half as much, and speech as a whole about 40% less. The saving is about $0.09 per exam,
or about $90 per 1,000 exams. Fixed lines are cached in memory on both paths, so the real figures are a little lower
for both. The panel's cost is the same either way and is larger than the speech cost.

## What adopting it as the default would take

In order; each is its own piece of work and none is filed yet.

1. **Check what it said.** Turn on output transcription in `GeminiLiveTts`, compare it with the text sent, and when they
   differ or no audio comes back, speak the line again through ElevenLabs and record the miss. Without this the tier
   should stay opt-in.
2. **Real caption timing.** Rescale the estimate to the audio's real length for streamed lines too, or align the audio
   and the text on the server.
3. **Speed.** Time-stretch the PCM on the server, or hide the Slower/Faster control and the second-language pace on this
   tier and say so.
4. **Languages and region.** Listen to Korean and Spanish lines; confirm where the audio is processed for EU tenants.
5. **Session reuse.** One Live session per exam instead of one per line would cut the setup wait, but a session that
   keeps earlier turns in context gives the model more room to answer instead of read; measure before doing it.

## Before the owner decides

These need the owner and are not done:

- Listen to a sample of the tier next to the Fast and Quality tiers. This spends a little on both providers.
- Add the Gemini key on the Hetzner host (`MindAttic__Vault__LLM__gemini__apiKey` in `/etc/gadfly/env`), set
  `Gadfly__Voice__Gemini__Enabled=true` and restart (`docs/DEPLOY.md`). Since GAD-T1086 the tier is not offered until
  both are set, its spend is metered, and a failed line is spoken through ElevenLabs instead.
- Sit one real session on the tier and compare first-audio time (`voice.question.firstAudio@gemini-4-live` in
  `/healthz/call-timings`) and caption drift with a session on Fast.

## Sources

- Google, Gemini API pricing: https://aistudio.google.com/docs/pricing (opened 2026-12-07; first 100,000 characters read)
- Google, Live API capabilities guide: https://aistudio.google.com/docs/live-api/capabilities (opened 2026-12-07)
- Gadfly, [speech-to-speech.md](speech-to-speech.md) (GAD-T500): ElevenLabs prices, cost assumptions, blueprint rules
- Gadfly, `docs/VOICE.md`, "Gemini 4 Live voice tier": how the prototype works and its one local measurement
- Web search results for the release date and the $0.023 and $0.08 per-minute figures: third-party comparison pages,
  not opened
