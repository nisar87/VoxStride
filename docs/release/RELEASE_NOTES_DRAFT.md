# VoxStride — release notes draft (candidate after 0.10.0; NOT a release)

No version number, tag or release has been made. This draft lists what is on `main` since v0.10.0 (`49918b5`) as
recorded in the phase files (`docs/intelligence/phases/U00.md`–`U06.md`, `G02-idle-memory.md`). Items marked
"owner check" have not yet been tried on a real PC with a real microphone and AI provider (`OWNER_VERIFICATION.md`).

## New

- **Background tasks.** Ask VoxStride to do a longer job in the background and keep talking; check, pause or stop it by
  voice. Tasks continue after a restart where that is safe. (U2; owner check OV-01)
- **Working in other apps.** VoxStride can read what is on screen in an app window, scroll, tick boxes, choose from
  lists, press safe key combinations, drag, and arrange windows side by side; layouts can be saved and restored as
  workspaces. Sign-in and security screens are never touched. (U3; owner check OV-U3-1..5)
- **Web research with sources.** VoxStride can read web pages privately (no scripts run), compare pages, extract tables,
  check and download files after you approve, and prepare forms that you approve before they are sent. (U4; owner
  check OV-U4-1..3)
- **Documents and spreadsheets.** Reads PDF, Word, Excel, PowerPoint, CSV, text and Markdown with page/sheet references;
  creates Word, PowerPoint and Excel files and checks them by reading them back; edits workbooks on a copy by default,
  or in place with your approval, a backup and undo. (U5; owner check OV-U5-1..4)
- **PC checks.** "Why is my PC slow?", "what starts with Windows?", "is my internet working?", battery and folder sizes;
  clean-up only to the Recycle Bin with an exact list you approve; opens the right Settings page or an app's own
  uninstaller. (U6; owner check OV-11, OV-12)

## Changed / fixed

- Clearer results: an action whose effect could not be confirmed is reported as "couldn't check", never as done (U1).
- Lower idle memory work (G-02) — measured on CI in `SYSTEM_REQUIREMENTS.md`.
- Updater: only accepts an installer whose file name matches the release version (this branch, IU-03).
- Uninstall removes the "Start with Windows" entry even when it was switched on inside VoxStride (this branch, IU-01).

## Known limitations

See `KNOWN_LIMITATIONS.md`. In short: the installer is not code-signed (Windows shows an "unknown publisher" warning);
real-PC voice, multi-monitor and live-provider behaviour are not yet verified by the owner; no software installation via
winget yet; no PDF writing or OCR; character art for five of six characters is still pending.

## Before this can be published (owner)

Licence review (`THIRD_PARTY_NOTICES.md` L-1..L-6), privacy text fix P-1 (`PRIVACY_AND_DATA_FLOWS.md`), signing
decision (`SIGNING_AND_DISTRIBUTION.md`), upgrade test from 0.10.0 on your PC (OV-08), version number and
`docs/releases/v<version>.md`.
