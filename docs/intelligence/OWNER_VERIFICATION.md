# Owner verification checklist

These items cannot be verified in CI or in the development sandbox. They need your PC, your accounts or your judgement. Each one stays open until you run it. Commands and steps are added as the phases deliver the features.

| ID | What | Why CI cannot do it | Phase | Status |
|---|---|---|---|---|
| OV-01 | Real microphone: wake word, conversation, barge-in and correction on your PC while a multi-step task runs | CI runners have no microphone or speakers | U2, U9 | open |
| OV-02 | Live provider behaviour with your own keys stored locally (Gemini Live voice; Claude/OpenAI/Gemini reasoning), with a budget you set | No production keys in CI; no paid calls without your approval | U9 | open |
| OV-03 | English, Urdu and mixed English/Urdu commands with real voices (consented recordings or live) | Needs real speakers | U9 | open |
| OV-04 | Multi-monitor and DPI scaling on your displays (see OV-U3-2) | Runner has one virtual display | U3, U10 | open |
| OV-05 | Physical GPU idle and active resource use per character mode | Runner renders on WARP software | U10 | open |
| OV-06 | Character visual acceptance: all six characters, normal and enlarged recordings, gestures and lip sync | Owner judgement; art pending | U10 | open (Nova face kit integrated; body kit and five masters pending) |
| OV-07 | Package install/update/uninstall on a disposable Windows VM (not your daily PC) | No disposable VM with consent yet | U6 | open |
| OV-08 | Install, upgrade from the previous version and uninstall on your PC; settings and keys preserved | Owner hardware and data | U12 | open |
| OV-09 | Live websites (optional) for browser cases, only with your permission per site | Fixture sites in CI | U4 | open |
| OV-10 | Signing and distribution decision (unsigned installer today) | Purchase or decision needed | U12 | open |
| OV-11 | On your PC, ask "why is my PC slow?", "what starts with Windows?", "is my internet working?", "how is my battery?" and compare with Task Manager (Processes, Startup apps), Settings › Network and the battery icon. Read-only; nothing changes | Real counters, registry inventories, network and battery exist only on your PC | U6 | open |
| OV-12 | Ask "what can I remove to free space?", choose a category, approve, and check the Recycle Bin holds exactly those files; ask it to open Settings › Apps › Startup; on a disposable app (not one you need), ask to uninstall it, finish the uninstaller, then ask whether it is gone | Real Recycle Bin, Settings and uninstallers | U6 | open |
| OV-U3-1 | "Put Edge and Notepad side by side", save as a workspace, close Notepad, restore: both windows in place, no duplicates | Real apps and your display layout | U3 | open |
| OV-U3-2 | Two displays with different scaling (e.g. 100 % + 150 %): arrange a window onto each display; unplug one and restore a workspace | Runner has one 96-DPI display | U3 | open |
| OV-U3-3 | A background task that operates an app window ("in the background, tick X in app Y") while you keep talking: confirmation prompts appear; your own UI commands keep working | Needs a real AI provider and desktop | U3 | open |
| OV-U3-4 | Refusals in real apps: Ctrl+L in Edge, Win+R, keys into Windows Terminal are refused with zero input; also check key chords with your Urdu keyboard layout / IME | Real apps and your keyboard layouts | U3 | open |
| OV-U3-5 | Extension 1.2.0 (page script 3) in your own browser: observe a page, then click; the right element is clicked; a draft form can be submitted after approval (an older extension must ask to be updated) | Your browser profile | U3 | open |
| OV-U4-1 | Real Edge private reader: the first research call starts headless Edge; nothing appears on screen | Your PC and Edge install | U4 | open |
| OV-U4-2 | `mail_draft_open` with your default mail app (Outlook/Mail/Thunderbird) and `calendar_create_event` opening in your calendar app | Your mail and calendar apps | U4 | open |
| OV-U4-3 | Real form fill and submit on a test form you control (not a live account) | Live site with your permission (with OV-09) | U4 | open |
| OV-U5-1 | Open the generated `.docx` in Word and `.pptx` in PowerPoint (B27/B30 style outputs): no repair prompt, layout readable | Microsoft Office is not on CI | U5 | open |
| OV-U5-2 | Open an edited workbook in Excel (B29 style edit on a copy of a real budget): no repair prompt, formulas recalculated, other sheets intact; then "undo that edit" | Microsoft Office is not on CI | U5 | open |
| OV-U5-3 | Read three of your real PDFs (kept local) and compare page references with what you see; report any page marked unread | Your documents stay on your PC | U5 | open |
| OV-U5-4 | With a real provider: B25 summary quality with references; B32 invoice extraction | Needs your provider keys (OV-02) | U5 | open |
| OV-U7-1 | On Windows, ask VoxStride to fix a small C# project, check the diff card, the change and "undo that patch"; check `code_build_plan` shows the command and that nothing is built | Real projects and Windows | U7 | open |
| OV-U7-2 | An independent reviewer writes a small capability against `VoxStride.Core.Sdk` and runs `CapabilityConformanceKit` (incl. a denied-permission case) | Independent reviewer | U7 | open |
| OV-U7-3 | Open a generated flowchart SVG and a composition PNG; judge readability | Visual judgement | U7 | open |
| OV-U7-4 | Decide the isolated build sandbox approach (ADR) | Owner decision | U7 | open |
| OV-U8-1 | Say "remember that I like short answers", restart, check it is used; "forget that"; check Settings › Memory | Real voice, restart | U8 | open |
| OV-U8-2 | In Urdu or mixed speech ask to remember something; expect a confirmation when the saved English text differs from your words | Your voice and language | U8 | open |
| OV-U8-3 | Have a two-step file task done in the background, say "save that as a workflow", review, run it with another file | Real AI provider and desktop | U8 | open |
| OV-U8-4 | Create a reminder a few minutes ahead; one notice, nothing runs; restart after it fired: no repeat | Real clock and restart | U8 | open |
| OV-U9-1 | Speak 10 commands each in English, Urdu and mixed (correction, long pause, background noise) in live mode; answer an irreversible question with "جی ہاں" and "نہیں" | Real microphone and accents | U9 | open |
| OV-U9-2 | With a background task typing into Notepad, hold a 30-turn live conversation incl. "stop"; note delays (a task step already holding the keyboard > 3 s still makes a command busy) | Owner hardware and live key | U9 | open |
| OV-U9-3 | Classic mode with Claude/Gemini/OpenAI: "why is my PC slow", "read my latest PDF"; compare the log line `tools offered=…/96 estTokens=…` with the provider's reported input tokens | Provider keys | U9 | open |
| OV-U9-4 | Set the daily limit just above today's use; confirm the 80 % warning, then that new requests stop with the limit message | Provider keys | U9 | open |
| OV-13 | On a disposable Windows VM or a PC you accept changes on: "find a free media player", "install VLC" (decline once, then approve; card shows exact id, publisher, version, source, licence), Stop during an install, "update VLC", then uninstall | Real winget installs change the machine; CI only runs winget read-only | U11-D | open |
| OV-STORE-1 | Settings › Permissions: tick "Let VoxStride open the Microsoft Store at a search". Say "get WhatsApp from the Microsoft Store": the Store opens at a search for WhatsApp; VoxStride says you install it yourself; nothing installs by itself. Untick it again and repeat: VoxStride says it is switched off and nothing opens | CI runners have no Microsoft Store app | finding 4 (2026-12-02) | open |
| OV-VOICE-1 | Live mode: ask for something that needs a "yes" while the character is talking. The Windows voice must not talk over the character; it reads the question only after the character stops, and it stops at once when you answer | needs speakers, microphone and a Gemini key | owner report 2026-12-02 | open |
| OV-FLAG-1 | "Create the Pakistan flag": PNG with the white hoist band (1/4), dark green field, white crescent and star | the AI must choose the geometry; CI checks the shapes with the official construction | owner report 2026-12-02 | open |
| OV-MAP-1 | "Create a Pakistan map with the big cities": PNG with the Natural Earth outline, neighbours, pale blue sea, cities at the right places, disputed Kashmir areas shaded and named in the footer | needs a reasoning provider | owner report 2026-12-02 | open |
| OV-MIC-1 | Correction P1: the mic button in every state. Mute/unmute 10 times; then turn Wi-Fi off, wait for "No connection to Google — click the mic to retry", turn Wi-Fi on and click the mic: it must reconnect. Also sleep/wake and lock/unlock with the mic muted (it must stay muted) and unmuted. If it still fails, send the "live" lines of the log (no keys or conversation text are written) | needs a real microphone, network and a Gemini key | correction 2026-12-02 | open |
| OV-DOC-1 | Correction P2: "Create separate PDF files with today's weather for Lahore, Karachi and Islamabad": three PDFs, each opening in a PDF reader, each with its own city's weather; ask also for Word and Excel versions | needs a reasoning provider and web search | correction 2026-12-02 | open |
| OV-BROWSER-1 | Correction P3: "Open the BBC website in Chrome" then "search for Lahore weather": both in Google Chrome (VoxStride's Chrome window), never Edge; with a browser that isn't installed (e.g. Brave) it must say so and ask, not use Edge | needs Chrome installed and a reasoning provider | correction 2026-12-02 | open |
| OV-APP-1 | Correction P4: "Open NetMerge" (desktop shortcut), "open net merge", and a portable program in a folder you name ("it's in D:\\Tools"); the portable one asks for your approval first | needs your installed apps | correction 2026-12-02 | open |
| OV-3D-1 | Correction P6: Appearance › Character style: "Automatic" shows Classic; "Cinematic 3D" shows the experimental notice | needs the app on your display | correction 2026-12-02 | open |
| OV-USAGE-1 | Owner log 2026-12-02: with the limit reached, a mic click shows "Daily limit reached · resets at 00:00" on the character and opens Reasoning providers; the limit resets at local midnight; after an evening of talking, the log's "usage counted" lines roughly match Google AI Studio's usage for the same hours | needs a Gemini key and the AI Studio usage page | 0.12.2 | open |
| OV-U12-1 | Live mode consent dialog and "microphone on / sending" indicator on an upgraded install (privacy finding P-1) | Real microphone and upgrade path | U12 | open |
| OV-U12-2 | Licence review: AI-generated character art rights, app icon origin, product licence, provider terms, DejaVu font licence text with the notices (L-1..L-5) | Owner/legal decision | U12 | open (owner decision) |
| OV-U12-3 | Interactive uninstall: keep/remove data and keys as chosen | Owner PC | U12 | open |
