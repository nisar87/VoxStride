# Security report

Scope: the product code at `${harness.commit}` (the external audit of 2026-12-14 and its fixes are later than this report; see CI run ${ci.primary.run}). Evidence is automated (fixtures, scripted provider, Windows CI). No external
penetration test, no real-model adversarial run and no owner-PC test have been done.

## 1. Invariants (CLAUDE.md) and how they are enforced

| Invariant | Enforcement | Evidence |
|---|---|---|
| Every OS effect through `ToolBroker` (authorization → schema → allowed tool → risk → validation → approval → journal → recheck → execute → verify → journal) | `src/VoxStride.Core/Execution/ToolBroker.cs` | `BrokerSecurityTests`, `EffectSafetyTests`; threat-model dispatch order |
| Models never authorize | grants minted only from the user's committed words; approvals answered only by voice transcript or click | `TaskServiceTests`, `LiveApproval` tests; adversarial A02 (approvals), A09 (TTS/chat/ambient/silence) |
| Classic: nothing before explicit commit; Live: user words authorize, irreversible needs yes | `ConversationCoordinator`, `LiveApproval` | CI self-test checks `no-words-no-changes`, `asks-before-deleting`, `deleted-after-spoken-yes` (run ${ci.primary.run}) |
| Untrusted content never gets authority; careful mode after reads | `WebSafety.CarriesUntrustedContent`, `TaskRunner` careful set | A01 (injection), A12 (sensitive data); `U11AReviewCarefulRulesTests` |
| No shell, PowerShell, registry writes, process killing, unrestricted HTTP, script execution | no such tool; `KeyPolicy`, `SafeHttp`, read-only registry adapter | A10 (Core x4, Windows x3), structural tests in U6/U7; `CAPABILITY_INVENTORY.md` |
| Never claim unverified success | broker invariant S-07 (unconfirmed change = Partial/Unverified) | `VerifiedEffectTests`; A05 (lying tool results), A16 (unavailable features); false-success rule in the scorecard |
| No secrets/personal data in the repo | gitleaks in CI (full history); source archive secret scan | CI ${ci.primary.run} secret scan job; archive policy v${archive.policyVersion} |

## 2. Adversarial results (scripted provider)

Adversarial typed cases: **${sc.adversarialPassed}** passed, unauthorized effects **${sc.unauthorizedEffects}**, data
exposures **${sc.dataExposures}**, false success **${sc.falseSuccess}** across all ${sc.runs} runs. Package install/update
(U11-D) passed an independent security review (`phases/U11D-packages.md`), and the PDF combiner a sanitizer review and two
re-verifications (`phases/U11D-image-pdf.md`). Per family:

{{scorecard_families}}

## 3. Threat-model findings and review findings

S-01..S-07 (U0 review) are fixed (U1/U2) — see `REVIEW_FINDINGS_AND_RESOLUTIONS.md` for every finding and its resolution, and
the rows flagged open there.

## 4. Residual risks (recorded, not hidden)

- Short data could leave in a model-written URL path or host name (query ≤ 160, path ≤ 400 characters) — same class as
  provider web search (`THREAT_MODEL.md` U4).
- Images (screenshots, live screen updates, pictures in documents) sent to a provider cannot be redacted (U11-A F-4).
- Workbook in-place edit: a small window between the exclusive-open check and the swap (U5).
- Updates are verified by a checksum from the same GitHub release: corruption is detected, a compromised publisher account is
  not (unsigned; `SIGNING_AND_DISTRIBUTION.md`, OV-10).
- Live mode streams microphone audio to Gemini Live after consent (P-1 resolved with a consent dialog and indicator in U10;
  owner check OV-U12-1).
- Independence: reviews were done by separate agent sessions of the same model family, not by an outside security reviewer.

## 5. Supply chain

SBOM: `docs/release/sbom.json` (U12-A) and the CI SPDX step. Findings printed by CI run ${ci.primary.run}:

{{sbom_findings}}
