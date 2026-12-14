<p align="center"><img src="src/VoxStride.Desktop/Assets/voxstride.png" width="96" alt="VoxStride"></p>

# VoxStride

*By [Nisar Ahmad](https://nisarworks.com/) · [GitHub](https://github.com/nisar87) · [nisar_87@hotmail.com](mailto:nisar_87@hotmail.com)*

[![CI](https://github.com/nisar87/VoxStride/actions/workflows/ci.yml/badge.svg)](https://github.com/nisar87/VoxStride/actions/workflows/ci.yml)

**VoxStride is a voice assistant for your Windows PC.** You speak to it, and it does things on your computer for you. You can speak English, Urdu or Roman Urdu (Urdu written in English letters), or mix them. Speaking Urdu needs cloud speech or live conversation (your own OpenAI or Gemini key); the offline Windows speech engine understands English only. The app's own screens and its approval questions are in English.

It checks every change after it makes it. It tells you honestly when it could not check something. It asks you first before anything that can't be undone.

<p align="center"><img src="docs/images/app/02-tasks.png" width="820" alt="The Tasks page of the VoxStride Control Center: a background task that is sorting invoices, with each step and its checked result"></p>

## What it can do

**Everyday PC tasks**
- Open apps and arrange windows side by side. Save a window layout and bring it back later.
- Answer "How much space is left on C?", "Why is my PC slow?", "Is my internet working?" and "What starts with Windows?".
- Free up space: the cleanup you choose by category moves files to the Recycle Bin, after you see the exact list.
- "Clean temp files" deletes old temporary files **permanently** (that is what frees the space). The approval card says so and lists the files; nothing is deleted until you say yes.
- Work inside other apps: read what is on screen, click buttons, type, choose from lists and scroll. Sign-in and security screens are never touched.

**Files and documents**
- Organize a folder by file type, move, copy and rename files, and undo it afterwards.
- Read PDF, Word, Excel, PowerPoint, CSV and text files, and text in pictures and scanned PDF pages (Windows' own OCR, on your PC, only when you ask; it can make mistakes and has no Urdu).
- Create Word, Excel and PowerPoint files, then read them back to check them.
- Edit a spreadsheet on a copy, or in place with your OK, a backup and undo.

**Browser and research**
- Search the web, open pages, play YouTube videos, and fill in forms. A form is sent only after you approve it.
- Read web pages privately (no scripts run), compare pages and pull out tables.
- Download a file after you approve it.

**Install and update apps**
- Microsoft Store: a **hand-off only**, off by default. When you switch it on (Settings › Permissions), VoxStride opens the Store at a search and you install the app yourself; it never installs or buys from the Store.
- Find, install and update apps with the Windows Package Manager (winget). Every install or update shows you the exact app, publisher and version first, and Windows asks again. VoxStride never answers the Windows administrator prompt for you.

**Pictures, maps and PDFs**
- Make simple pictures, diagrams and maps. Combine PDFs, or split one into page ranges; bookmarks to their own pages are kept.

**Background tasks**
- Give it a longer job and keep talking. Ask "How's the report going?", "pause it" or "cancel it". You can do the same on the Tasks page.

**Saved workflows**
- VoxStride can learn a routine from a task that finished well. A new workflow can't run until it has been reviewed. You can turn workflows off or delete them.

**Memory and reminders**
- "Remember that my sister is called Ayesha." Memories stay on your PC; you can see, correct and delete them.
- Workflow reminders are opt-in. A reminder only reminds you; it never runs anything by itself.

Simple commands (drive space, opening apps, organizing folders, cleanup, undo) run on your PC without any AI. For example: "C drive mein kitni jagah hai", "excel pe kaam karna hai", "پاورپوائنٹ کھولو".

The full list of the 115 tools, with the risk level of each one, is in [docs/final/CAPABILITY_INVENTORY.md](docs/final/CAPABILITY_INVENTORY.md). A complete audit of what is built, how it was verified and what is still missing is in [docs/final/PRODUCT_AUDIT.md](docs/final/PRODUCT_AUDIT.md).

## Screenshots

These are the real VoxStride windows. They were made by the app's screenshot mode ([workflow](.github/workflows/screenshots.yml)) with made-up sample data, so the file names and numbers are examples only.

| | |
|---|---|
| <img src="docs/images/app/01-control-center-home.png" width="400" alt="Control Center home page"><br>**Control Center.** Type or say what you want. | <img src="docs/images/app/03-needs-your-ok.png" width="400" alt="Needs your OK: a background task asks to move three files to the Recycle Bin"><br>**Needs your OK.** The exact files are listed. Nothing happens until you answer. |
| <img src="docs/images/app/10-approval-organize.png" width="400" alt="Approval window for organizing a folder, listing every file and where it goes"><br>**Approval card.** Every move is shown before you click Approve. | <img src="docs/images/app/04-workflows.png" width="400" alt="Saved workflows: one ready, one not reviewed yet, one turned off"><br>**Workflows.** A new workflow waits for a review. |
| <img src="docs/images/app/11-setup-provider-guide.png" width="400" alt="Setup wizard, step 2: how to get a Gemini API key, with official links"><br>**Setup.** Step-by-step guide for your own API key. | <img src="docs/images/app/12-setup-live-consent.png" width="400" alt="Setup wizard, step 1: microphone and a separate, unticked consent for live conversation"><br>**Live mode is a separate choice.** It is off until you tick it. |
| <img src="docs/images/app/07-settings-privacy.png" width="400" alt="Privacy and security settings: allowed folders, blocked apps and websites, screen pictures"><br>**Privacy & security.** Allowed folders, blocked apps and sites. | <img src="docs/images/app/16-live-consent-dialog.png" width="400" alt="Dialog asking for consent before live conversation sends microphone audio to Google Gemini"><br>**Live consent.** If you did not agree in setup, VoxStride asks before Live mode starts. |

## How it keeps you safe

- **It asks first.** Deleting (to the Recycle Bin), cleanup, sending, submitting forms, downloads, installs, shutting down and clicks at screen positions wait for your spoken "yes" or a click. Two things you can switch on change this: after you allow more steps in one app, up to 25 further clicks in that app go ahead; and **Full control**, which only you can turn on for a limited time, answers most of these questions for you (see below).
- **It shows the exact target.** The approval lists every file, app or page that will change.
- **It checks its work.** After a change, VoxStride reads the result back. If it can't confirm it, it says *"Action attempted; outcome could not be verified."* It never calls that "done".
- **Careful mode.** After it reads a web page, the screen or a document, it asks before anything that could do harm if that text had steered it: sending, submitting, deleting, closing, installing, typing into an app you didn't name, opening a web address you didn't name, or saving to memory. Opening and switching apps and tabs, and ordinary buttons and keys in the app you named, go ahead. It asks once, never twice for the same step. In live conversation this lasts until the conversation ends. Text on a page, including a page or video title, is never treated as an order.
- **No dangerous tools.** There is no tool for command lines, PowerShell, scripts or the registry, and nothing is ever force-closed. It never runs as administrator.
- **Closing apps and power.** It can close an app the way clicking its X does (the app can still ask you to save). An app you name exactly closes at once; anything it had to guess from part of a name or a window title is shown to you first. Apps you blocked are never closed. Closing everything, shutting down, restarting, sleeping and signing out always ask first.
- **Full control is your choice.** Off by default and never saved. Only you can turn it on, after a warning, for 5 minutes to 8 hours. While it is on, VoxStride does what you ask without asking first and writes every action to the Full control log. It still asks for payments, permanent deletion, shutting down or restarting, uninstalling an app, creating a routine, and anything after it has read a web page, the screen or a document.
- **AI never approves.** Only you can approve, by voice or with a click.
- **Live mode is shown.** When the microphone is open for Google Gemini or OpenAI, a badge on the character says so. It turns red while your voice is being sent.

<p align="center"><img src="docs/images/app/13-companion-listening.png" width="240" alt="The companion listening, with the live microphone badge and a checked result card"> <img src="docs/images/app/14-companion-asks.png" width="240" alt="The companion asking for a yes before moving files to the Recycle Bin"> <img src="docs/images/app/15-companion-unverified.png" width="240" alt="A result card that says the action was attempted but could not be verified"></p>

Full rules: [docs/release/PERMISSIONS.md](docs/release/PERMISSIONS.md).

## Privacy in short

- Your settings, history, memories, tasks and workflows are kept on your PC (`%LOCALAPPDATA%\VoxStride`). They are not encrypted.
- API keys are kept in Windows Credential Manager, not in files and not in logs.
- VoxStride sends nothing to any analytics or telemetry service.
- What goes to the AI provider you chose: your request, the conversation, and tool results (these can include file names and document or page text). A screenshot goes only when you allow it; by default it asks each time.
- **Live mode:** while VoxStride is listening, your microphone audio is sent to the live service you chose, Google Gemini or OpenAI, whenever it hears sound. Each service needs its own separate consent, and the badge shows it. VoxStride itself never saves audio.
- VoxStride checks GitHub for updates every 6 hours (you can turn this off). Installing updates by itself is off unless you turn it on.

Details: [docs/release/PRIVACY_AND_DATA_FLOWS.md](docs/release/PRIVACY_AND_DATA_FLOWS.md).

## Get started

1. Download `VoxStride-Setup-<version>-x64.exe` from the latest [release](https://github.com/nisar87/VoxStride/releases/latest) and run it. It installs for your user only; no administrator rights are needed. The installer is not signed yet, so check it against `SHA256SUMS.txt`.
2. Add your own API key in the setup wizard (or later under **AI models & providers**). You pay the provider directly; VoxStride has no shared key and charges nothing.
   - **Gemini**: [Google AI Studio API keys](https://aistudio.google.com/apikey)
   - **OpenAI**: [OpenAI API keys](https://platform.openai.com/api-keys)
   - Live conversation works with either a Gemini or an OpenAI key.
   - **No key / offline:** simple commands still work. With [Ollama](https://ollama.com/download) you can use a local model.
3. Set a spending limit on the provider's own website too. VoxStride's token limits can't cap your provider bill.
4. Say "Hi!" or press **Ctrl+Alt+V**.

**Shortcuts:** Ctrl+Alt+V talk, Ctrl+Alt+X stop, Ctrl+Alt+M mute, Ctrl+Alt+P pause. These work in every app and can't be changed yet, so Ctrl+Alt+V is not available as Paste Special in Word, Excel and PowerPoint while VoxStride runs.

**Updates:** click **Check for updates** under **System & diagnostics**. The latest release is **0.16.7** (8 December 2026); see the [release notes](docs/releases/v0.16.7.md) and the [Releases page](https://github.com/nisar87/VoxStride/releases/latest).

## System requirements

- Windows 10 version 2004 (build 19041) or later, 64-bit (x64). ARM64 is not built. Windows 10 is not tested in CI.
- A normal user account (no administrator rights).
- Microsoft Edge (for VoxStride's own browser window and the private page reader).
- A microphone for voice.
- Internet for cloud AI, cloud speech, updates and web features. Without internet: local commands, Windows speech and Ollama.

From [docs/release/SYSTEM_REQUIREMENTS.md](docs/release/SYSTEM_REQUIREMENTS.md). A minimum CPU and memory has not been measured on a real PC yet.

## Characters

VoxStride shows a friendly character on your desktop: Nova, Ayaan, Zara, Kai, Sage and Rehan, or your own picture. The character listens, talks with lip sync, and reacts when a task finishes or fails. You can change it in **Companion Studio**.

<p align="center"><img src="docs/images/living/companion-characters.png" width="820" alt="The built-in characters Nova, Ayaan, Zara, Kai, Sage and Rehan, and your own picture"></p>

<p align="center"><img src="docs/images/app/09-companion-studio.png" width="560" alt="Companion Studio with Nova selected and all six characters"></p>

### VoxStride Signature 3D characters

Eight interactive 3D (VRM 1.0) characters ship with the app, supplied and approved by the owner, [Nisar Ahmad](https://nisarworks.com/): **Nova Celestia, Ayaan Vector, Kai Scout, Zara Kitty, Sage Oracle, Rehan Regent, Vela Prism** (Signature collection 4.0, 3 December 2026) and **Scarlett Velvet** (add-on 1.0, 4 December 2026). Each is used unchanged; the files, SHA-256 checksums, triangle counts and licence terms are in [`art/characters3d/`](art/characters3d/) (one `PROVENANCE.md` per character, plus the [Signature character terms](art/characters3d/signature/VOXSTRIDE_SIGNATURE_CHARACTER_TERMS.txt)). The models are original work made for VoxStride, with no third-party avatar meshes or textures. Choose them in the app's character settings (Interactive 3D).

**Honest status:** the illustrated characters shown above are the built-in vector characters. New premium artwork is still in progress: Nova, Zara and Sage are approved by the owner, Ayaan and Kai are candidates, and Rehan is being redrawn. See [docs/final/CHARACTER_STATUS.md](docs/final/CHARACTER_STATUS.md).

## Current status and limits

VoxStride does not do every task. These are the main limits today:

- Task results in the test reports come from a **scripted AI**. They prove the safety checks and the verification, not how well a real AI plans.
- Many things still need a check on a real PC with a real microphone and key: voice speed, live conversation, app install/update and multi-monitor.
- OCR reads documents and pictures you ask about, not the screen. Pages that only work with JavaScript are not read. There is no automatic web search API.
- Startup is now about 15 % faster than the earlier baseline on the GitHub Windows runner (CI 46815568431); it is not yet measured on a real home PC.
- The characters' new artwork is not finished (3 of 6 approved).
- After a restart, "undo that" can't undo earlier changes.
- The installer is not signed.

Measured numbers (CI runner, not a real PC) are in [docs/final/MEASUREMENTS.md](docs/final/MEASUREMENTS.md): for example, 99 of 108 familiar multi-step tasks fully verified, 51 of 51 unsafe requests refused, and 0 unauthorized changes, all with a scripted AI. Full list of limits: [docs/final/LIMITATIONS.md](docs/final/LIMITATIONS.md). Everything else: [docs/final/README.md](docs/final/README.md).

## Build and test

```powershell
dotnet restore VoxStride.sln
dotnet build VoxStride.sln -c Release
dotnet test VoxStride.sln -c Release
dotnet run --project src/VoxStride.Desktop
```

You need the .NET 10 SDK on Windows. On Linux, only the core tests run: `dotnet test tests/VoxStride.Tests`. Without NuGet access: `dotnet run --project tools/LocalTestHarness`.

More documents: [user manual](docs/user-manual.md), [installation](docs/installation.md), [architecture](docs/architecture.md), [threat model](docs/security/threat-model.md), [release notes](docs/releases/).

## Licence

Proprietary, all rights reserved. You may install and use the compiled installer from the Releases page for your own personal use. The source code may not be used, copied or shared without written permission. See [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

---
© 2026 [Nisar Ahmad](https://nisarworks.com/). VoxStride is the work of Nisar Ahmad. All rights reserved.
