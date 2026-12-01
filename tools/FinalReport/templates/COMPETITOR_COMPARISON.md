# Competitor comparison

**No competitor was run.** Hands-on tests need paid plans, accounts, Insider builds or real model keys, which this work may
not use. Everything about other products below is a **claim from their own public pages**, with the source; it is not
comparable with VoxStride's scripted numbers (different tasks, models and environments) and supports **no ranking**. No
superiority claim is made.

## 1. Measured vs not tested

| Product group | VoxStride measured on the same fixture? | Competitor measured? |
|---|---|---|
| Direct desktop assistants D1–D12 (`competitors.json`) | VoxStride: scripted suite only | **NOT TESTED** |
| Specialists S1–S5 (PC Manager, PowerToys, Voice Access, VoiceAttack, Power Automate) | — | **NOT TESTED** |
| General computer-use agents (Copilot Actions, Operator, Claude computer use, UFO²) | — | **NOT TESTED** |

## 2. Public claims (from `docs/intelligence/SCORECARD.md` section 4, verbatim)

{{scorecard_claims}}

## 3. Desk research register (`docs/intelligence/competitors.json`)

{{competitors}}

"Documented" counts capabilities the vendor's own page describes; it is not verified behaviour, and silence on a page is
not counted as a weakness (`GAP_REGISTER.md` rule).

## 4. What can honestly be said

- VoxStride's own measured properties (scripted): adversarial ${sc.adversarialPassed}, unauthorized effects
  ${sc.unauthorizedEffects}, approvals bound to exact payloads, careful mode after untrusted content, local acknowledgement
  p95 ${res.enqueue-status.commitAckMs.p95} ms.
- Where others publish results and VoxStride has none: open-ended computer use with a real model (their benchmark claims vs
  no real-model run here); app install/update and labelled raster drawing are open gaps on `main` (G-2, G-1).
- A fair comparison needs the same fixture tasks run on each product by the owner with lawful access (master plan 9.1),
  at least 3 attempts per case and the same verifier.
