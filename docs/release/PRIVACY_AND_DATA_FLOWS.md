# Privacy and data flows (U12 slice A, from the code at `8304157` + this branch)

Draft for the owner and a privacy review. Every statement cites the code; where the code and the in-app text disagree,
that is listed as a finding (section 6). Paths: `%LOCALAPPDATA%` = `C:\Users\<user>\AppData\Local`.

## 1. Data stores on the PC

| Store | Path | Contents | Retention | Protection |
|---|---|---|---|---|
| Settings | `%LOCALAPPDATA%\VoxStride\settings.json` (`AppSettings.cs:135-136`) | All settings incl. name the user gave, companion personality text, allowed folders, blocked apps/sites, Twitch channel | Until changed or uninstall | Plain JSON in the user profile (NTFS user ACL). Keys are **not** here (`AppSettings.cs:157-163`) |
| API keys / Ollama address | Windows Credential Manager, targets `VoxStride/provider/{openai,gemini,ollama}` (`AppHost.cs:34`, `WindowsServices.cs:38-82`) | Provider keys | Until removed in Settings or uninstall with data removal | Credential Manager generic credentials, `CRED_PERSIST_LOCAL_MACHINE` (`WindowsServices.cs:54`): per user, DPAPI-protected by Windows, not roaming |
| History, journal, undo, usage, standing rules | `%LOCALAPPDATA%\VoxStride\voxstride.db` (SQLite, WAL) (`SqliteStore.cs:29-30`, schema `:57-79`) | Run summaries, tool events with **schema-redacted** arguments (`ToolBroker.cs:291-326`), file-move manifests with full source/destination paths, token usage, permission rules. Transcript text only if "Retain transcripts" is on (`SqliteStore.cs:188`, default off `AppSettings.cs:84`); a transcript hash is always stored | **No automatic expiry**; user can clear history (undo data optional) (`SqliteStore.cs:263-268`) | Not encrypted |
| Remembered facts | `%LOCALAPPDATA%\VoxStride\memory.json` (`AppHost.cs:155`) | Facts the user asked it to remember | Max 200, oldest dropped (`MemoryTools.cs:15`, `:91`); "Forget everything" button (`MainWindow.xaml.cs:424-431`) | Not encrypted |
| Tasks | `%LOCALAPPDATA%\VoxStride\tasks.json` (`AppHost.cs:244`) | Background task goals, steps, results | Active tasks + last 200 finished (`TaskStore.cs:30`) | Not encrypted |
| Workspaces | `%LOCALAPPDATA%\VoxStride\workspaces.json` (`AppHost.cs:176`) | Saved window layouts (app/window titles) | Capped count (`WindowTools.cs:230`) | Not encrypted |
| Document backups | `%LOCALAPPDATA%\VoxStride\document-backups\` (`AppHost.cs:208`) | Full copies of documents before in-place edits | 100 files / 30 days / 1 GiB (`DocumentBackups.cs:17-21`) | Not encrypted; contains user document content |
| Browser profile | `%LOCALAPPDATA%\VoxStride\BrowserProfile` (`PlaywrightBrowserController.cs:22`) | Cookies, site storage and sign-ins of VoxStride's own Edge window | Until uninstall with data removal | Edge's own protection |
| Characters | `%LOCALAPPDATA%\VoxStride\Characters3D\`, `Characters2D\`, companion picture (`MainWindow.Studio3D.cs:191`, `ArtisticCharacter.cs:55`, `App.Companion.cs:261-265`) | Copies of models/pictures the user imported | Until uninstall with data removal | — |
| Diagnostics log | `%LOCALAPPDATA%\VoxStride\logs\voxstride.log` + 4 rotated files (`DiagnosticsLog.cs:14-29`) | Events, timings, HTTP host+path+status (`HttpLogging.cs`), errors. User words/replies only when "Include what I say in the diagnostics log" is on (default off, `AppSettings.cs:109`, applied at start `App.xaml.cs:85`) | 5 × 5 MB rotation | Every line passes `Log.Redact` (API keys, bearer tokens, key query parameters, password/secret fields) (`Log.cs:80-99`). File paths and window titles are **not** redacted |
| Update download | `%TEMP%\VoxStride-Update\VoxStride-Setup-<v>-x64.exe` (`UpdateService.cs:51`) | Installer | **Never deleted** (finding P-6) | — |

Audio is never written to disk by the app (`DiagnosticsLog.cs:19`; no audio sink in the code). Screenshots for the AI
are sent in memory and not saved (`ScreenTools.cs:38`).

## 2. Outbound network destinations

| Destination | When | What is sent | Gate | Code |
|---|---|---|---|---|
| `api.openai.com`, `generativelanguage.googleapis.com` (reasoning) | A typed/voice command the local router cannot handle | Instruction text, conversation context, tool results (which can contain file names, page text, document excerpts), tool schemas; a PNG screenshot when `screen_look` runs | Provider chosen by the user with their own key; screenshots need approval each time by default (`AppSettings.cs:103`, `ScreenTools.cs:33-38`) | `ClaudeProvider.cs:11,49`, `OpenAIProvider.cs:14,50`, `GeminiProvider.cs:13,49` |
| `http://localhost:11434` (Ollama) | When Ollama is the provider | same, stays on the PC (or the address the user typed) | user choice | `OllamaProvider.cs:17` |
| OpenAI `/v1/audio/transcriptions`, Gemini `generateContent` (cloud speech) | Classic voice commands, while the user gives an instruction | WAV of the utterance | "Use cloud speech recognition" (`CloudSpeechConsent`, default off) (`AppHost.cs:299`) | `CloudSpeech.cs:52,99` |
| OpenAI `/v1/audio/speech`, Gemini TTS | Natural voice replies | Reply text | "Natural voice" (default on, `AppSettings.cs:37`) **and** a key | `CloudSpeech.cs:151,235` |
| **Gemini Live** `wss://generativelanguage.googleapis.com/…BidiGenerateContent` | Live companion mode | **Microphone audio whenever the local level detector hears sound above the noise floor (plus a short pre-roll), no wake word needed**; typed text; screen images when "Glance at my screen" is on | Live mode (default **on**, `AppSettings.cs:58`), "start listening at launch" (default on, `:60`), a Gemini key and microphone consent (`App.Companion.cs:95`). Screen glances need `LiveScreenComments` and screen policy "whenever it needs to" (`AppHost.cs:368`). Pauses after 20 quiet minutes (`AppSettings.cs:70`) | `GeminiLive.cs:16,74,79`; VAD gate `LiveCompanion.cs:366-395` |
| **OpenAI Realtime** `wss://api.openai.com/v1/realtime` | Live companion mode when OpenAI is the live service | **Microphone audio whenever the local level detector hears sound above the noise floor, no wake word needed**; typed text | Live mode, an OpenAI key and the separate OpenAI live-audio consent (`LivePrivacy.cs` `OpenAIConsentText`); agreeing for Gemini never covers OpenAI, and the reverse | `OpenAIRealtime.cs`, `AppHost.cs` (live transport selection) |
| `api.github.com/repos/nisar87/VoxStride/releases/latest`, `github.com/.../releases/download/...` | Update check every 6 h (default on) and on request; download when the user installs or auto-install is on (default off) | `User-Agent: VoxStride/<version>`, IP address | `AutoCheckUpdates` (`AppSettings.cs:42`) | `UpdateLogic.cs:11`, `UpdateService.cs:29-31`, `App.xaml.cs:220-251` |
| Any https site (private reader) | `web_research`/`web_extract`/`web_compare`/downloads | HTTP GET with `User-Agent: VoxStride/1.0 (reader on the user's request)`; robots.txt honoured; private/loopback addresses refused at connect time | User request; blocked-site list | `SafeHttp.cs:40-60`, `WebPolicy.cs:87-92` |
| Sites opened in VoxStride's Edge window (incl. `bing.com`, `youtube.com`, `chatgpt.com`) | Browser tools | Normal browsing from the dedicated profile | User request | `WebTools.cs:144`, `PlaywrightBrowserController.cs:89,137` |
| `irc-ws.chat.twitch.tv` | Twitch co-host on (default off) | Anonymous read-only login, `JOIN #channel` | `TwitchCoHost` setting | `TwitchCoHost.cs:84,108-113` |
| `www.msftconnecttest.com` | "Is my internet working?" diagnosis | DNS lookup + one HTTP GET | User request | `Network.cs:25-26`, `PcDiagnostics.cs:463-478` |
| Browser extension | Only via native messaging to the local app | Page structure of the current tab, on sites the user granted (`optional_host_permissions`) | Per-site permission in the browser | `extension/manifest.json`, `extension/background.js:36-53` |

Text in pictures and scanned PDF pages is read on the PC by Windows' built-in OCR (`src/VoxStride.Ocr/WindowsOcrEngine.cs`); nothing is sent anywhere for
OCR. Like any document text, what OCR reads becomes a tool result, which goes to the reasoning provider when the AI handles the request.

No telemetry or analytics endpoint exists in the code (searched all `HttpClient`, `ClientWebSocket` and Playwright
navigations in `src/`).

## 3. Consent gates (as implemented)

Privacy consent and microphone consent in setup (`SetupWizard.xaml.cs:94-110`); microphone off ⇒ muted, no wake word,
no live (`App.xaml.cs:105`, `AppHost.cs:544`, `App.Companion.cs:95,117`); cloud speech separate opt-in; screen capture
policy Ask each time / Never / When needed; transcript retention and conversation logging opt-in; Twitch opt-in;
auto-install of updates opt-in.

## 4. Diagnostics export

"Save diagnostics report" writes a zip chosen by the user (`MainWindow.xaml.cs:147-170`, `DiagnosticsReport.cs:53-75`):
`environment.txt` (Windows version, executable path, microphone device names, which keys are present — not the keys —
and every setting except name/personality/picture/model paths), `runs.json` (last 200 runs: tool names, outcomes, no
arguments), and the log files. It contains the Windows user name inside paths, allowed-folder paths, window titles and
file names from logs; the in-app message says "It has no API keys, audio or files" — accurate, but users should be told
it contains paths and names before they share it (finding P-5).

## 5. Uninstall

Interactive uninstall asks whether to remove `%LOCALAPPDATA%\VoxStride` and the four Credential Manager entries; silent
uninstall removes them without asking (`installer/VoxStride.iss` `CurUninstallStepChanged`). `%TEMP%\VoxStride-Update`
is not removed.

## 6. Findings

| ID | Severity | Finding | Suggested resolution |
|---|---|---|---|
| P-1 | **High (disclosure)** | Setup (`SetupWizard.xaml:24`) and the Privacy page (`MainWindow.xaml:168`) say standby audio "stays on this PC and is never stored or uploaded" and only instruction **text** goes to the provider. In live mode (on by default once a Gemini key and mic consent exist) microphone audio above the noise floor is streamed to Google without a wake word (`LiveCompanion.cs:366-395`, `App.Companion.cs:95`), and there is no separate consent for it (cloud speech consent is not checked for live). | **Resolved in U10 (branch `feature/u10-task-ux`, owner decision 2026-12-01: keep streaming, disclose and gate it):** wording corrected in setup, Overview welcome, Voice, Privacy and `docs/user-manual.md` (a test scans every Desktop UI file and the manual for the old claims); separate live-audio consent (`AppSettings.LiveAudioConsentVersion`, `LivePrivacy.ConsentVersion`) in setup, Voice settings and a one-time trusted dialog before Live first starts — pre-U10 settings read as 0, so upgraded installs are asked and never stream silently; `LiveCompanion` refuses to start and drops every frame without it (`LiveOptions.MayStreamAudio`); an always-visible companion badge and the tray tooltip follow the real send state (`MicOpenForService`/`SendingAudio`). Evidence: `U10LivePrivacyTests` (mutation-checked). Owner check: real Live session on hardware. |
| P-2 | Medium | No automatic retention limit for `voxstride.db` history/journal and file-move manifests (paths). | Add a retention setting (e.g. 90 days) with undo-data exception. |
| P-3 | Medium | Stores are unencrypted (settings, memory, tasks, history, document backups). Keys are protected. | Document; consider DPAPI for memory/tasks/backups. |
| P-4 | Low | Natural voice is on by default: reply text goes to OpenAI/Gemini TTS when a key exists. Not stated on the Privacy page. | Mention in the Privacy page. |
| P-5 | Low | Diagnostics zip contains user name in paths, folder names, window titles. | Warn in the save dialog; optionally redact the profile path. |
| P-6 | Low | Downloaded installers accumulate in `%TEMP%\VoxStride-Update` (~89 MB each, CI run 46516794316 size 88 773 335 bytes). | Delete older installers before a new download. |
| P-7 | Low | Silent uninstall deletes all user data and keys (by design, CI asserts it). Managed/scripted uninstalls (winget, MDM) therefore wipe data with no prompt. | Offer `/KEEPDATA`; document. |
| P-8 | Info | Tool results sent to cloud providers can include document text, page text and file names the user asked about; there is no separate data-minimisation filter beyond schema redaction for logs. | Document in the user privacy notice. |
