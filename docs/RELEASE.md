---
layer: release
status: living
---
# Gadfly — Release charter

> The one finish line this repo is working toward. Every open ticket in this repo sits under one of the epics
> below, and every epic is part of the milestone. Work that does not fit is out of scope until this milestone is
> reached (owner, 2026-11-27, MAT-T319).

## 1. What this is
Gadfly Exams: a Blazor Server + SQL Server web platform where a talking examiner runs a spoken Socratic exam over
an instructor's own course material, an AI panel and a blind human grader score it, and a person approves every
grade. Underneath sit the Socratic engine and the original personal-introspection CLI (`gadfly`).

## 2. The milestone: Gadfly local pilot with Erin {#milestone}
- **Milestone:** MS-7, "Gadfly local pilot with Erin". It follows MS-2 ("Text-only Socratic exam in the CLI",
  all 15 members closed) and takes over the earlier "Production and pilot" plan, whose Azure hosting is gone.
- **Published means:** not a public release. Gadfly is reachable by Erin for the pilot, hosted on the
  MindAttic Hetzner server (owner override, 2026-11-28, GAD-T784..T786 reopened) rather than from
  the local Release deploy (now `<Release folder>\Gadfly`) as originally planned post-Azure-decommission (MAT-T297).
- **The natural stopping point:** the product is built (docs/MASTER-PLAN-STATUS.md, docs/DESIGN.md mark almost
  every part "built"); what is missing is a real teacher using it. When Erin has built an exam from her own
  material, run at least five real voice sessions, and her feedback is filed as tickets, Gadfly has answered the
  question the pilot exists to answer (docs/PILOT.md) and the next direction can be chosen from evidence.

## 3. Done when (acceptance checks)
1. build — `Gadfly.slnx` builds clean on main.
2. exists — `<Release folder>\Gadfly\Gadfly.Server.exe` (the local pilot host).
3. signoff — Erin's pilot: her course and exam exist, five or more real voice sessions are reviewed, and her
   feedback is filed as Gadfly tickets (GAD-T66).

## 4. Epics, in priority order
| Priority | Epic (ticket) | What it delivers | Features |
|---|---|---|---|
| done | GAD-T784 Move Gadfly to Hetzner | Gadfly hosted on the MindAttic Hetzner server (closed: children done) | GAD-T785, GAD-T786 |
| done | GAD-T826 Pilot readiness | A local pilot host and the owner's pilot decisions (closed) | GAD-T827, GAD-T828 |
| 800 | GAD-T829 Proven with a real instructor | The pilot run end to end, the grading-quality evidence it yields, a verified live host | GAD-T66 Pilot with Erin (890: T664 demo org, T665 course, T666 five sessions, T667 feedback), GAD-T884 Live host verified (870: T868), GAD-T830 Grading quality evidence (880: T670 fast-model agreement, T614 Spanish tester validation) |

After this milestone come MS-158 "Gadfly 1.1: the known gaps closed" and MS-159 "Gadfly 2.0: ready for institutions",
the finished product. Both are approved and queued; [SPEC.md](SPEC.md) holds every story.

## 5. Out of scope (not before this milestone)
- Azure hosting: decommissioned 2026-11-26 (MAT-T297) and not coming back. Hetzner hosting (GAD-T784..T786)
  is in scope as of 2026-11-28 (owner override; see Decision record).
- Public launch, billing, SSO and the legal set: not before the pilot's verdict. They are MS-159 in SPEC.md, after
  the known gaps (MS-158).
- New exam languages beyond English, Korean and Spanish; Spanish stays human-approved until a native tester
  validates it (GAD-T614).
- Permanent rejections (Azure, automated integrity verdicts, AI-text detection, stored video or audio, a typed quiz
  mode, spoken read-back, human or bust avatars and the Greek theme, audit-generated sweeps) are on the **Never in
  the product** list in [SPEC.md](SPEC.md).

## 6. Current verified state
- MS-2 reached: `gadfly exam` runs a grounded, Legion-judged Socratic exam in the terminal (GAD-T26..T38).
- The web platform's exam, grading, calibration, integrity, privacy and admin parts are built
  (docs/DESIGN.md §1, docs/MASTER-PLAN-STATUS.md); English, Korean and Spanish exams (GAD-T596's children
  GAD-T607..T613 closed).
- Shared run menu: `run.ps1 -Redeploy` puts Gadfly.Server, Gadfly.Worker and `gadfly.exe` in
  `<Release folder>\Gadfly\`, one flat Release copy (commit 80248d3; flattened by MAT-T550).
- Azure deploy scripts removed after the decommission (commit 1789669, GAD-T804).

## 7. Decision record
- 2026-11-27 — charter drafted from README/DESIGN/MASTER-PLAN-STATUS/PILOT/DEPLOY and the open tickets; Legion
  vote: Approve, 9/9 voters (plurality quorum reached, consensus 1.0); no dissent (all voters routed through the xai provider).
- 2026-11-28 — owner-requested epic GAD-T833 "Professional UI overhaul" (priority 1000) worked ahead of the pilot epics and
  closed: Greek theme replaced, orb-only examiner pulsing per spoken word, login-first startup (brochure at /about), every
  published exam open to every student with a type-to-filter list, exams always spoken (Text mode removed), five
  screenshot refinement passes (GAD-T848, T850, T852, T853, T854).
- Triage: 13 open (plus this job ticket) → done 2 (GAD-T806, GAD-T596), duplicate 1 (GAD-T514 of GAD-T670), wont-do 3 (GAD-T784..T786, Hetzner hosting), kept 7, new tasks 2 (GAD-T831, GAD-T832).
- 2026-11-28 — owner override: reopened GAD-T784..T786 (and the portfolio-wide MAT-T221/T222/T223/T227/T228/T246)
  to host Gadfly on a new Hetzner server, ahead of the local pilot milestone this charter had scoped it against.
  Direct owner instruction, not a Legion vote.
- 2026-11-30 — MAT-T360 consolidation: 12 open → done 1 (GAD-T867, 177b0f6), superseded 1 (GAD-T869 by Agency
  MAT-T221), wont-do 0, kept 10 (GAD-T868 reworded, Azure parity dropped, now under new feature GAD-T884); MS-2..MS-6
  accepted as reached (every member closed); spec: built 37, active 7 tasks, next milestones 14 stories (MS-158, MS-159).
- 2026-11-30 — MAT-T462 source-to-sea pass (MAT-T469): epics renamed to outcomes; GAD-T953 folded into GAD-T948; see SPEC.md section 8.
