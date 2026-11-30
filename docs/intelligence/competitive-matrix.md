# VoxStride competitive matrix (documentation-only desk research)

Access date: 2026-11-30. Method: official product pages, official docs and project repositories only. Nothing was installed, downloaded or bought, so nothing here is hands-on verified. Full data with per-capability notes: `competitors.json`.

Legend: **D** = documented in the official source; **D\*** = only partly documented (see note in JSON); **?** = not mentioned (unknown, not evidence of absence). "Lang" = the source states language coverage (AYO documents English-only speech; Urdu is documented only by D1 Caelia and D2 MYRAA).

| ID | Product | Avatar | Voice | Dict | Wake | Intr | Local | PCdiag | Clean | UIA | Brws | Docs | Bg/par | Persist | Reuse | Approve | Undo | Priv | Lang |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| D1 | Caelia | ? | D | ? | D | D | ? | D* | ? | D | D | D | D | ? | ? | ? | ? | D | D |
| D2 | MYRAA | D* | D | ? | D* | ? | ? | ? | ? | D | D | ? | ? | ? | D* | D* | ? | D | D |
| D3 | ActionWright | ? | D | D | D | ? | ? | ? | D* | D | D | D | ? | ? | ? | D | D* | D* | ? |
| D4 | Jarvis Desktop (Concept Bytes) | ? | D | ? | D | ? | ? | D* | ? | D | ? | D | ? | ? | ? | D | D | ? | ? |
| D5 | Braina | ? | D | D | ? | ? | D | D* | ? | D | D* | D | ? | ? | D | ? | ? | D | D |
| D6 | AYO | ? | D | ? | D | ? | D* | D* | ? | D | ? | D | D* | ? | D | D | ? | D | D |
| D7 | Asyris | D | ? | ? | ? | ? | ? | D* | ? | ? | ? | D* | ? | ? | D | ? | ? | ? | D |
| D8 | Ari VoiceCommand | D | D | ? | D | D | D | ? | ? | D* | ? | ? | ? | D* | D* | D* | ? | D | D |
| D9 | Tessa / WinCompanion | D | D | ? | D | ? | D | D | D* | D* | ? | ? | D* | D | D | D | ? | D | D* |
| D10 | Aemyos (desktop-agent-ai) | D* | D | ? | ? | ? | ? | ? | ? | D | D | ? | ? | ? | ? | D* | ? | D* | D |
| D11 | Wyzer | D | D | ? | D | D | D | D | ? | D | D | ? | D* | D* | ? | D | ? | D* | ? |
| D12 | Mira | D | D* | ? | D | ? | D | ? | ? | ? | ? | ? | ? | ? | D* | D | D* | D* | ? |
| **VS** | **VoxStride d133566 (own code, CI evidence)** | V | V | ? | V | V | V* | V* | V | V | V | V* | – | – | – | V | V | V | ? |
| S1 | Microsoft PC Manager | ? | ? | ? | ? | ? | ? | D | D | ? | ? | ? | ? | ? | ? | ? | ? | D* | D |
| S2 | Microsoft PowerToys (incl. Workspaces) | ? | ? | ? | ? | ? | ? | D* | ? | D* | ? | D* | ? | ? | D | D | D | ? | ? |
| S3 | Windows Voice Access | ? | D* | D | ? | D | D | ? | ? | D | ? | ? | ? | ? | D | ? | ? | ? | ? |
| S4 | VoiceAttack | ? | D* | ? | ? | ? | ? | ? | ? | D | ? | ? | ? | ? | D | ? | ? | ? | ? |
| S5 | Power Automate Desktop | ? | ? | ? | ? | ? | ? | ? | ? | D | D* | ? | ? | ? | D | ? | ? | ? | ? |

VoxStride row: **V** = verified by VoxStride's own tests/CI at `d133566` (see `CAPABILITY_INVENTORY.md`), **V\*** = partial (Local: Ollama provider and Windows speech, no local live voice; PCdiag: free space/drives only; Docs: create xlsx/csv/txt/md/html only, no reading), **–** = missing, **?** = untested (dictation into any app; Urdu). This row is self-assessed from code and CI, not a hands-on comparison.

Column key: Avatar = animated character; Voice = voice conversation; Dict = dictation; Wake = wake word; Intr = interruption/correction; Local = local/offline models; PCdiag = PC management/diagnostics; Clean = storage cleanup; UIA = desktop UI automation; Brws = browser automation; Docs = documents/Office; Bg/par = background/parallel tasks; Persist = task persistence across restart; Reuse = reusable workflows/skills/macros; Approve = approvals/permissions; Undo = undo; Priv = privacy controls; Lang = multilingual.

Not in the table (no product documents it clearly): **unseen_gui_tasks** (GUI work happening invisibly). ActionWright and AYO say the opposite: their actions or progress are visible to the user.

## Product profiles (paraphrased)

### D1 Caelia: askcaelia.com
- Voice-first Windows 10/11 64-bit assistant. It has a live voice channel with interruption and a wake word.
- Background AI agents run several long tasks side by side, and a live "agent workspace" view shows their progress.
- Controls apps, files, settings and clipboard. Browser automation covers search, form fill and returning results with links. Handles documents and PDFs. Reachable from WhatsApp.
- Supports English, Urdu or a mix of both.
- One-time licence (price not on page) plus BYOK (Gemini, OpenRouter, ChatGPT, Vertex AI or Caelia Cloud). Setup takes about 10 minutes.

### D2 MYRAA: aimyraa.com
- Voice-controlled, screen-aware Windows 10/11 assistant with realtime English and Urdu voice.
- Has a named companion character; animation is not described.
- Lists 100+ desktop and browser tools: mouse/keyboard control, files and browser workflows. Also memory and camera.
- PKR 799/month for one device. BYOK Gemini and/or OpenAI keys stored locally. Payment is verified manually.

### D3 ActionWright: actionwright.com
- Windows dictation (Ctrl+Space into the active field) plus an AI task agent, distributed through the Microsoft Store.
- Automates desktop UI and browsers, including form flows. It pauses for login or 2FA.
- Reads and summarizes PDF, DOCX and XLSX files.
- Sensitive actions need confirmation. File work is limited to folders the user selects, and deletions go to the Recycle Bin.
- BYOK across five providers (OpenAI, Gemini, Grok, OpenRouter, Anthropic), with keys in the OS credential vault.

### D4 Jarvis Desktop (Concept Bytes): jarvisdesktop.com
- Iron Man-style voice assistant with the "Jarvis" wake word. Desktop control falls back to on-screen clicking.
- Click approval for delete, force-quit, install and overwrite. The prompt shows the exact command, and a timeout counts as "no".
- One-click undo for project organization tasks.
- Connects to Gmail, Calendar, Google Docs, Slack and Home Assistant, and builds on-screen widgets.
- Account required and no API keys needed. Version labels on the site are inconsistent (2.5 vs 1.0.0).

### D5 Braina: brainasoft.com
- A long-running dictation and assistant suite. Dictation into any app works online or offline, with AI correction.
- Runs local LLMs on CPU/GPU, chats with local documents (RAG) and does offline transcription.
- Supports custom voice commands, macros, hotkeys, scheduling and reminders. Keystroke/mouse automation and "Large Action Model" automation are described.
- Tiers: Lite free; Pro $99/1 yr; Pro Plus $199/2 yr; Pro Ultra $299/3 yr. BYOK OpenAI on Pro and above.
- Claims 90–100+ languages (Urdu not named). Mobile companion apps provide remote control.

### D6 AYO: heyayo.com
- Windows 10/11 beta v3.0.1, dated 2026-11-23. On-device "AYO" wake word. Speech is English only.
- Asks before sending, paying or deleting, and never types passwords. Offers incognito mode, memory deletion and a memory viewer.
- Reads PDF, Word, spreadsheet and text files. Supports reminders and timed screen checks.
- "Your Usual" saves setups, and taught steps can be replayed without calling a model.
- Paid in credits: free daily allowance, then $5 one-time up to $99.99/month. Requirements are published (minimum 8 GB RAM, AVX2 CPU).

### D7 Asyris: asyris.tech
- Windows 10/11 and Linux voice assistant with 318 system commands, user-defined scenarios, Agent and Vision modes, and a 3D avatar.
- Supports presentations and has Telegram and streaming plugins.
- One-time licence plus an optional Pro subscription. Russian is the default site language.

### D8 Ari VoiceCommand: GitHub, MIT
- Open-source Python Windows assistant. Latest release v1.2.3 (01 Oct; year not shown). 13 stars.
- Has a desktop character with mood, a wake word, interruptible answers and memory. Supports SKILL.md skills, MCP and plugins.
- Fully local stack available (Ollama, Whisper, CosyVoice3) as well as hosted or OpenAI-compatible providers.
- Supports Korean, English and Japanese.

### D9 Tessa / WinCompanion: GitHub, MIT
- C#/.NET 8 WPF companion (README says 2.0.0). Has animated reminder characters and a renameable wake phrase.
- Shows drive space, per-program memory use and IP address. Tidies Downloads. Reminders survive restarts. User-taught "Routines".
- Allow/Deny approval cards, PowerShell approval modes and an action log. Asks before sending screenshots or clipboard contents to the cloud.
- Uses a free Gemini key or local Ollama, LM Studio or llama.cpp. Can install apps with winget as a fallback.

### D10 Aemyos (desktop-agent-ai): GitHub, MIT
- Python Windows voice agent with an overlay and screen vision. README references v1.8. Last commit 2026-09-27.
- Automates desktop UI (apps, clicks, Explorer, Settings). An optional Chrome extension handles browser tabs and forms.
- Destructive actions such as emptying the Recycle Bin or restarting need spoken confirmation.
- BYOK: Anthropic plus Groq, or OpenRouter. Supports 5 languages.

### D11 Wyzer: GitHub, MIT
- Local-first Python assistant on Ollama, with an animated character, wake word and stop/cancel interruption.
- Uses Windows UI Automation and Chrome via CDP. Includes a read-only system diagnosis tool.
- Confirmations are bound to the exact action and arguments. Multi-step plans can be paused, resumed or stopped, and they persist.

### D12 Mira: wardderekreynolds.ca
- Windows x64 companion, v0.5.1 overview. Animated avatar with expressions and speaking animations, plus a wake-word mode.
- Local Ollama models, Whisper and Qwen3-TTS. No cloud account or API key needed.
- Code edits are proposed for review, with backups. Mic, camera and file access are permission-based. Has a memory vault.

### S1 Microsoft PC Manager
- Free Microsoft maintenance tool for Windows 10 (build 19042+) and Windows 11.
- One-click health check, plus cleanup of storage, large and duplicate files.
- Pop-up management and a toolbox. Keywords on the page reference startup apps, processes and uninstall.

### S2 PowerToys / Workspaces
- Free, open-source Windows utility suite.
- Workspaces captures a set of apps with their window positions and CLI args, then relaunches them from a shortcut. It confirms before running unsigned EXEs.
- Also includes FancyZones, Command Palette, Advanced Paste (optional AI), Text Extractor (OCR), File Locksmith, and PowerRename with undo.

### S3 Windows Voice Access
- Built into Windows 11 22H2 and later. Speech recognition runs on-device and works offline.
- Dictation with voice correction. Opens and switches apps, browses the web and handles email by voice. Users can create voice shortcuts.

### S4 VoiceAttack
- Windows voice macro tool, v2.2 (beta 2.2.0.6). Commands trigger keys, mouse, joystick and hotkeys.
- Macros support loops, variables and plugins.
- Trial is limited to one profile with 20 commands. Full use needs a paid registration key.

### S5 Power Automate Desktop
- Microsoft RPA. Desktop UI automation works through UI-element selectors, with a recorder, click/keystroke actions and data extraction.
- The fetched page does not cover licensing, OS requirements, AI features or scheduling.

## Documented strengths to respect
- **Urdu/English voice** is already documented by two direct rivals: Caelia (mixed Urdu/English) and MYRAA (realtime Urdu).
- **Parallel background agents with a visible workspace:** Caelia.
- **Interruptible live voice:** Caelia, Ari and Wyzer. Voice Access offers voice correction.
- **Fine-grained approvals:** Jarvis (exact-command click approval, timeout means deny); Wyzer (confirmation bound to action and arguments); Tessa (Allow/Deny cards, action log); ActionWright (folder scopes, 2FA pause); AYO (send/pay/delete gates, never types passwords).
- **Undo:** Jarvis offers one-click undo of organization tasks. ActionWright and Tessa send deletions to the Recycle Bin.
- **Dictation into any app:** ActionWright, Braina, Voice Access. Braina and Voice Access also do this offline.
- **Local/offline models:** Braina, Ari, Tessa, Wyzer, Mira. Voice Access speech is on-device.
- **Animated characters:** Ari, Tessa, Wyzer, Mira, Asyris (3D).
- **Broad BYOK provider choice:** ActionWright (5 providers), Caelia (5 options).
- **Office file reading** (PDF, DOCX, XLSX): ActionWright, AYO. Braina also has local document RAG.
- **Privacy UX:** AYO (incognito mode, memory viewer and deletion); Tessa (prompts before uploads, no telemetry stated).
- **Free system specialists** set the bar for maintenance and workspace features: PC Manager (cleanup and health check) and PowerToys Workspaces (app layouts).

## Open questions requiring hands-on testing
- How reliable and fast desktop and browser automation actually is for each direct competitor (no product publishes success rates).
- Whether Caelia's parallel agents really run unseen without taking over the foreground. Whether any product does GUI work off-screen.
- How good the Urdu recognition and speech output are for Caelia and MYRAA, including code-switching.
- What happens to in-flight tasks after a crash or restart (only Tessa's reminders and Wyzer's plans are documented).
- Whether approval gates actually cover all destructive paths, and whether they hold up against prompt injection from on-screen or web content.
- Prices not on the fetched pages: Caelia's licence, ActionWright, Jarvis plans, Asyris, VoiceAttack, Power Automate.
- What AYO's "taught steps" and Braina's "Large Action Model" automation actually do.
- Real memory and CPU footprint, and wake-word false-trigger rates.
- Latest release dates for the GitHub projects (some pages were rate-limited; Mira's GitHub releases were not located).
