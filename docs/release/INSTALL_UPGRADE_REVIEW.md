# Install, upgrade, uninstall and migration review (U12 slice A)

Reviewed: `installer/VoxStride.iss`, `scripts/Test-Installer.ps1`, `.github/workflows/ci.yml` (job `windows`) and
`release.yml`, `src/VoxStride.Core/Updates/UpdateLogic.cs`, `src/VoxStride.Desktop/UpdateService.cs`,
`App.xaml.cs:215-290`, settings/database migration code. Last two releases: v0.10.0 (`49918b5`, 2026-11-29) and v0.9.2.

## 1. How it works today

- Per-user Inno Setup installer, `{localappdata}\Programs\VoxStride`, `PrivilegesRequired=lowest`, Windows 10 2004+
  (`MinVersion=10.0.19041`), x64 only. Fixed `AppId`, so a newer installer upgrades in place; `CloseApplications=yes`.
- User data lives outside the program folder (`%LOCALAPPDATA%\VoxStride`), keys in Credential Manager, so upgrades do
  not touch them. Settings load tolerates unknown/missing fields and falls back to defaults on a corrupt file
  (`AppSettings.cs` `Load`); SQLite schema is versioned with `PRAGMA user_version` and `CREATE … IF NOT EXISTS`
  (`SqliteStore.cs` `Migrate`); JSON stores tolerate missing files.
- In-app update: check GitHub latest release → download installer + `SHA256SUMS.txt` → verify → run installer
  `/SILENT /CURRENTUSER /CLOSEAPPLICATIONS /relaunch=1` → app exits → installer relaunches it with `--updated`.

## 2. Test matrix

| # | Scenario | Covered by | Status |
|---|---|---|---|
| 1 | Clean install (silent, per-user, no admin), uninstall registration, native-host manifest + registry, extension files, licence files | `Test-Installer.ps1` steps `install-exit-code` … `licence-and-notices` (CI `windows` job, every push; e.g. run 46516794316: install 12 s, exit 0) | **Automated (CI)** |
| 2 | Installed app starts, smoke test, companion self-test, idle CPU/memory gates | `Test-Installer.ps1` `smoke-test`, `companion-selftest`, `idle-*`, `mode-*-runs` | **Automated (CI)** |
| 3 | Uninstall removes app, native-host keys, data folder (silent) | `uninstall-exit-code`, `app-removed`, `browser-host-unregistered`, `data-removed` | **Automated (CI)** |
| 4 | Uninstall removes the "Start with Windows" Run value set from the app's settings (long and 8.3 short spelling), and leaves other Run values alone | steps `startup-entry-removed`, `other-startup-entries-kept` (this branch, IU-01) | **Automated (CI)**, evidence in section 3 |
| 5 | Interactive uninstall: "keep my data" keeps settings/history/keys; "remove" removes all four credentials | — | **Manual (owner, OV-08)** |
| 6 | Upgrade from v0.10.0 and v0.9.2 (install old release, configure, install candidate over it) | — (CI installs only the fresh build) | **Not covered.** Proposed CI addition (not made here; CI file owned by another agent): download the previous two release installers via the REST API, verify their SHA-256 against their `SHA256SUMS.txt`, install, write a synthetic `settings.json` + `cmdkey` test credential + a history row, install the candidate, assert all three survive and the app starts |
| 7 | Settings and keys preserved across upgrade | as #6 | **Manual (owner, OV-08)** until #6 exists |
| 8 | Database/settings migration from older schema | Persistence tests cover the current schema; no fixture of an older `voxstride.db` | **Gap**: add a v0.9.x database fixture (synthetic) to `tests/VoxStride.Tests.Persistence` |
| 9 | Rollback after a bad update | — | **Not supported**: Inno replaces files in place, there is no "previous version" kept; a user reinstalls an older installer manually from Releases (the updater never downgrades). Document in troubleshooting |
| 10 | Offline / failed update check | Update check exceptions are caught and logged; shown only when the user asked (`App.xaml.cs:247-250`); no automated test of the Desktop path | **Partial** (logic reviewed; owner to try "Check for updates" offline) |
| 11 | Update integrity (host pinning, checksum required, re-hash before launch, no downgrade, prerelease ignored, installer version = tag) | `UpdateLogicTests` (Linux + Windows CI and offline harness), incl. new `InstallerMustCarryTheReleaseVersion` (mutation-checked) | **Automated** for the pure logic; download/launch path only by review |
| 12 | Update authenticity against a compromised release account | — | **Not possible today** (same-origin checksum); see `SIGNING_AND_DISTRIBUTION.md` |
| 13 | Setup recovery: corrupt `settings.json` | `AppSettings.Load` falls back to defaults (code review) | Partial (no test; Desktop not compiled offline) |
| 14 | Unsigned installer SmartScreen experience | — | Manual (owner), blocked on OV-10 |

## 3. Defects found

| ID | Defect | Fix |
|---|---|---|
| IU-01 | The app's own "Start with Windows" setting writes `HKCU\…\Run\VoxStride` (`AppHost.ApplyStartup`). The installer only removes the value it created through its optional `startup` task (`uninsdeletevalue`), so after uninstall Windows keeps a Run entry pointing to a deleted exe. | **Fixed** in `installer/VoxStride.iss` (`RemoveOwnRunValue`, at `usUninstall` while the exe exists): removes only the `VoxStride` value, only when its exe equals `{app}\VoxStride.exe` after long-path expansion (8.3 spellings match). Evidence: the CI run on the test-only commit `437c8b9` (46533257618) was **cancelled** before the installer step and proves nothing; run **46533934686** on `a606733` (test, no fix) **failed at `startup-entry-removed`** (long-path value) — the defect is confirmed; run **46536314480** on `578b266` (first fix, substring match) passed it. The 8.3-short-path variant and the `other-startup-entries-kept` check were added after review; their CI result is in the coordinator report — if the runner volume has no 8.3 names the log says so and only the long path is exercised. |
| IU-02 | Silent uninstall deletes all user data and provider keys without asking (CI asserts this). Scripted uninstalls (winget, MDM, IT tools) wipe data. | Not changed (behaviour decision). Suggest a `/KEEPDATA=1` parameter. |
| IU-03 | The updater accepted any `VoxStride-Setup-*-x64.exe` asset of the latest release, even one named for another version (stale or misnamed upload ⇒ older build installed while reported as the new version). | **Fixed** in `UpdateLogic.Evaluate`; test `InstallerMustCarryTheReleaseVersion` (mutation-checked: removing the check fails 2 cases). |
| IU-04 | Upgrades never delete files that a new version no longer ships (Inno default). Today harmless (checked: v0.9.2 and v0.10.0 shipped no assets the current build drops), but a removed asset or plug-in DLL would linger. | Not changed. Option: `[InstallDelete]` for specific obsolete files when one is removed. |
| IU-05 | Downloaded installers are never deleted from `%TEMP%\VoxStride-Update`. | Not changed (see privacy P-6). |
| IU-06 | The `release.yml` version input is not checked against the previous release (must be higher) or against `Directory.Build.props`. The updater would ignore a lower one, so users would not get it. | Recommend a check in the release workflow (CI file not edited here). |
| IU-07 | Uninstall stops the app with `taskkill /IM VoxStride.exe /F` (`[UninstallRun]`): forced, no chance to flush the journal; it also targets other sessions' processes of the same name that the user can access. | Low; consider asking the app to exit first. |
