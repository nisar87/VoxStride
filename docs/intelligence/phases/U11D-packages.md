# U11-D (packages) — G-2: approved install and update of free applications

Status: **IMPLEMENTED; VERIFIED_FIXTURE (core, fake winget); real winget VERIFIED read-only on the Windows CI runner;
real install/update end-to-end BLOCKED-owner.** Branch `feature/u11d-packages` (from `feature/u11c-acceptance-complete`
11ee572, merged with `origin/main` 1e603fd). Not merged to main.

## What was built

| Tool | Risk / mutates | Tasks | Claims | Notes |
|---|---|---|---|---|
| `apps_search_packages` | Read / no | allowed | none | `winget search` on the allowed source + `winget show` per hit (time budget 45 s): id, name, publisher, version, homepage, licence, cost note (`free_licence` / `free_listed` / `paid_or_trial` / `unknown`, a labelled heuristic), installer host. `untrusted: true`, provenance text says these are manifest claims. |
| `apps_install_package` | **High** / yes | **never** | `ui:foreground` + `apps:packages` (write) | Exact id + pinned version (default: latest, shown and bound), scope `user` (default) or `machine`. |
| `apps_update_package` | **High** / yes | **never** | same | Must be installed; target must be newer; card shows old → new. |
| `apps_check_package` | Read / no | allowed | none | Reconciles: still running / exit code meaning / winget version / Windows' installed-apps change. |

Code: `src/VoxStride.Core/Packages/Winget.cs` (policy, `WingetCommand`/`WingetArgs` templates, exit codes, table/show
parsers, cost heuristic, version compare), `src/VoxStride.Core/Tools/PackageTools.cs` (services, evidence, 4 tools),
`src/VoxStride.Windows/WingetHost.cs` (locate + Authenticode, process runner, job), AppHost (3 lines).

## Security design (CLAUDE.md, master plan §4, U6 package bullet)

- **Fixed executable.** Only the `Microsoft.DesktopAppInstaller_8wekyb3d8bbwe` package (kernel32 package APIs, current
  architecture, highest version), under `%ProgramFiles%\WindowsApps`, not a reparse point, WinVerifyTrust valid and signer
  `CN=Microsoft Corporation, O=Microsoft Corporation`. Never PATH or the shadowable execution alias. Absent → refused with
  "get App Installer from the Microsoft Store yourself". Re-verified before every run.
- **No arbitrary command line.** `WingetCommand` has an internal constructor; only `WingetArgs` builds it. Argument list,
  `UseShellExecute=false`, stdin closed, `--disable-interactivity`. Ids `\A…\z` ASCII `Publisher.Package` (msstore:
  `9…`/`XP…` product ids), versions and search words pattern-checked in the tool and again in the template (throws).
  Never `--force`, `--override`, `--custom`, `--ignore-security-hash`, `--ignore-local-archive-malware-scan`,
  `--manifest`, `--location`, `--header`, `--silent`, `--skip-dependencies`, `--allow-reboot` and others (enumerated test).
- **Sources.** `PackageServices.AllowedSources`, default `{ winget }`; msstore is known but off (different licensing; needs
  source agreements). Configurable in code only (no Settings UI yet).
- **Agreements.** `--accept-package-agreements` only if the manifest has agreements AND they are listed on the approved
  card; `--accept-source-agreements` only for msstore installs (off by default). Search/list/show never accept anything.
- **Approval (A02).** Digest over operation, source, scope, target and installed version, agreement flags and the
  manifest's id/version/publisher/installer type/URL/SHA-256/licence/pricing/agreements/dependencies. Before starting:
  winget re-verified, manifest re-read with the pinned version, installed version re-listed; any change → nothing starts.
  No installer SHA-256 → refused. Not in `LiveApproval.AutoInLive`.
- **Elevation.** `--scope user` by default; `machine` card says Windows will ask for administrator permission and the user
  decides. No `runas`; VoxStride never interacts with UAC.
- **Interruption (A08).** A step waits ≤ 25 s (under the broker's 60 s). Stop ends the wait only — the host has no API to
  stop an install. Attempt remembered (≤ 16); a second install/update of the same package is refused while it runs;
  `apps_check_package` reconciles. Read-only query children are VoxStride's own and are stopped on timeout.
- **Verification.** Verified only if winget lists the exact target version AND Windows' uninstall registrations (U6
  `IInstalledAppInventory`) show a related new/changed entry. Winget-only (e.g. MSIX), inventory-only, restart-needed and
  exit-0-but-absent are Partial/Unknown with a plain message. Failures (UAC declined/cancelled, hash mismatch, policy,
  no applicable installer, …) are explained and the PC state is re-checked ("not installed (checked)"). Launch check is
  left to `apps_launch` (the tool message says so; B11).
- **B10.** Search output and any web research are untrusted; descriptions tell the model to state sources, flag paid/trial
  apps and never buy. Paid/trial packages are flagged on the card ("I won't buy anything").

## Tests

Offline harness after merging main and the review fixes: **1659 passed, 0 failed** after merging main 66a5d25 (1595 on the review commit; 1581 before the review) (1507 at the branch base; 1579 before the merge). New: `tests/VoxStride.Tests/Intelligence/PackageTests.cs`
(72 cases incl. theories) over `PackageFakes.cs` (fake winget answering in winget's text format; no process exists):
exact argument vectors for every template; forbidden options never emitted; injection refused for ids (`x; rm`,
`--override`, `-h`, spaces, quotes, newline, unicode hyphen/em dash, `&`, `|`, paths, URLs, fullwidth, bidi), versions and
search words — at tool level nothing reaches winget and no card is shown; search provenance/untrusted/cost flags; parser
(spinner `\r`, truncated `…` ids, wide CJK names, `<1.0`, bad URLs/hashes); exact card lines; declined → nothing; forged
digest → `approval_mismatch`; manifest changed after approval → `changed_since_approved`; different version → new card;
replayed approval for another scope refused; machine scope card; agreements; paid flag; no hash refused; already
installed / msstore off; UAC declined; hash mismatch; restart needed; winget-only and exit-0-absent not claimed;
interrupted install reconciled and retry refused; cancelled wait leaves the installer running; update card/vector/verify;
update refusals; installed version changed after approval; placement (risk, tasks, live, claims, family); idle.

Mutation checks (each made the named tests fail; restored): M1 manifest re-check removed → `A_manifest_changed_after_approval_starts_nothing`;
M2 verification ignores Windows inventory → `Winget_success_without_a_new_windows_registration_is_not_claimed`, `Verification_needs_both…`;
M3 install always accepts package agreements → 4 tests; M4 id regex `$` instead of `\z` → `Package_ids…("A.B\n")`;
M5 in-progress reconciliation removed → `Interrupted_install…`, `Cancelling_the_wait…`; M6 scope dropped from digest →
`Approval_replayed_for_a_changed_scope_is_refused`; M7 query may start with `-` → `Search_words…("-e")`.

Windows CI (run 46614893170, all jobs green), `tests/VoxStride.Tests.Windows/WingetWindowsTests.cs`, read-only, real winget:
located `…\WindowsApps\Microsoft.DesktopAppInstaller_1.26.510.0_x64__8wekyb3d8bbwe\winget.exe`, Authenticode valid,
signer `CN=Microsoft Corporation, O=Microsoft Corporation, …`; `--version` v1.11.510 (run directly from the package path
works); `search PowerToys` parsed (Microsoft.PowerToys@0.102.3101 first); `show` parsed id/version/publisher/MIT/
github.com/SHA-256 present → `free_licence`; `list` of a non-installed id → 0x8A150014; `list Git.Git` → row "Git 2.56.1".
Nothing installed, no setting changed, no agreement accepted.

## Independent security review of cd1d321 (all fixed, `PackageReviewTests`)

| # | Finding | Fix | Failing-before evidence (fix reverted → test fails) |
|---|---|---|---|
| G2-1 | Third-party text reached the model unmarked (refusals, install/update/check results incl. failures, verification text) | Every install/update/check result is wrapped `untrusted: true` on all paths; validation refusals carry only the validated id and pattern-checked versions (`SafeVersion`) | marker removed → `G2_1_an_instruction_like_package_name_turns_careful_mode_on_for_every_outcome`; old refusal text → `G2_1_refusals_returned_without_a_marker_carry_no_third_party_text` |
| G2-2 | Card's installer not bound to the install scope | `winget show` gets the same `--scope` in validation and in the re-check before start | scope dropped → `G2_2_show_uses_the_install_scope…` |
| G2-3 | `\r` inside values and first-wins duplicate keys | Text before a `\r` other than winget's spinner/progress redraw taints the line (show → refused, table row dropped); duplicate top-level or section keys → refused | each reverted → `G2_3_embedded_carriage_returns_and_duplicate_keys_are_parse_failures` |
| G2-4 | Two-way substring / version-only registration match | Exact normalised name (brackets, version/arch words removed) AND publisher (company suffixes ignored) when both known; documented that winget list and ARP are not independent | old match → `G2_4_an_unrelated_registration…`, `G2_4_a_registration_from_another_publisher…` |
| G2-5 | Agreements cut to 200 chars but accepted | Shown in full (≤ 40 lines × 1000 chars, no control chars) or not accepted (card says so; winget stops) | flag always passed → `G2_5_agreements_are_shown_in_full_or_not_accepted` |
| G2-6 | Binding missed card fields | `BindingText` adds name, publisher URL, homepage, licence URL, copyright, free trial and a SHA-256 of description + tags | name/licence removed → `G2_6_…(name)`, `(license)` |
| G2-7 | Signer substring match; Process not disposed; attempts lost on restart | RDN parse (exactly one CN and one O = "Microsoft Corporation"; root not pinned, residual); exit code captured on `Exited` and the Process disposed; `JsonPackageAttemptStore` (`%LOCALAPPDATA%\VoxStride\package-attempts.json`, ≤ 16, ids/versions only, tampered entries ignored) and `IWingetHost.Reattach(pid, start time)` | store ignored → `G2_7_an_install_running_across_a_restart…`; RDN cases in `WingetWindowsTests.Signer_check_requires_microsoft_corporation` (Windows CI) |

Residuals: `apps_update_package` shows the manifest without `--scope` (winget upgrades in the installed scope, which
VoxStride can't read reliably); architecture/locale selection is winget's default for both show and install on the same PC.

## Not done / BLOCKED (honest)

- **Real install/update E2E: BLOCKED-owner.** The repo's `VoxStride.InstallFixture` is a local installer, not a winget
  package; winget can install a local manifest only after `winget settings --enable LocalManifestFiles` (an administrator
  setting change), which is not made on the runner or anywhere. Installing a third-party package in CI was not done
  (brief: prefer not). Windows B10.variant.02 / B11.variant.01 stay **recorded fail** (their rig does not register the
  package tools and the fixture app isn't a winget package; reason text updated). Not in `KnownProductFailures` (core list
  unchanged; no case flipped).
- **OV-13 (owner, disposable VM or a PC you accept changes on):** 1) "find a free media player" → check the shortlist names
  sources and cost notes; 2) "install VLC" → card shows `VideoLAN.VLC`, VideoLAN, exact version, winget, GPL licence,
  `get.videolan.org`/host, scope "just for you"; decline once (nothing happens); approve, finish the installer (UAC if asked)
  → "verified" only when Settings › Apps also lists it; 3) press Stop during an install → "may still finish"; ask "did it
  install?"; 4) "update VLC" when an update exists → old → new card, then "open VLC". 5) Uninstall with `pc_uninstall_app`.
- Non-English Windows display languages: since handoff item 4 (2026-12-02) `show` labels are read in all 10 languages winget
  is translated into (`WingetLabels`, from winget's own resources; Chinese full-width colon handled); other languages still
  give no version and the tools refuse to ask for approval (safe). Korean "Homepage" and French "Publisher Url" have no colon
  in winget's translation, so those optional fields stay empty there. Download size is not reported by winget. msstore: no version pinning (off by default).
- No deterministic `IntentRouter` route (deliberately; avoided per coordination).

## For the coordinator

- PROGRESS: G-2/G-10 — IMPLEMENTED, VERIFIED_FIXTURE; real winget read-only VERIFIED_WINDOWS_CI (run 46614893170);
  install/update E2E BLOCKED-owner (OV-13).
- GAP_REGISTER: G-2 and G-10 → mostly closed (fixture + read-only real); remaining: real lifecycle (OV-13), localisation of
  `show` parsing, Store source.
- capabilities.json / CAPABILITY_INVENTORY / capability_families.json: 4 tools (`apps_search_packages`,
  `apps_install_package`, `apps_update_package`, `apps_check_package`), family `packages`; regenerate with
  `tools/CapabilityInventory`. Tool count 97 → 101 (`U9ToolSelectionTests`).
- OWNER_VERIFICATION: add OV-13 above.
- Shared files touched: `AppHost.cs` (4 lines after the U6 block), `Ux/ToolLabels.cs` (4 labels + the `apps:packages` resource), `DesktopResources.cs` (`Packages` const, 2 sets, 1 line),
  `TaskRunner.NeverInTasks` (1 clause), `ToolSelection.cs` (new `packages` family), `LiveCompanion.Describe` (4 labels),
  `U9ToolSelectionTests` (catalog + count), `IntegrationU7U9Tests` (decision tables), `TypedWindowsAcceptanceTests.U11C.cs`
  (B10/B11 reason text only), `docs/release/PERMISSIONS.md`, `docs/intelligence/THREAT_MODEL.md`. Not touched:
  `IntentRouter`, `RunCoordinator`.
- Prompt note (RunCoordinator not edited): consider one line telling the model to use `apps_search_packages` → user picks →
  `apps_install_package`, and `apps_launch` for the launch check.
