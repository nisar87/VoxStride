# VoxStride tester guide (one page)

Thank you for trying VoxStride. It is a voice assistant for Windows that does things on your PC when you ask. This page gets you started and tells you how to report a problem.

## 1. Install
1. Download `VoxStride-Setup-<version>-x64.exe` from the [latest release](https://github.com/nisar87/VoxStride/releases/latest) (Windows 10 2004+ or Windows 11, 64-bit). No administrator rights are needed.
2. Windows may say "Windows protected your PC" because the installer isn't signed yet. Choose **More info → Run anyway**, only if you downloaded it from the link above. (`SHA256SUMS.txt` on the same page lets you check the file.)
3. VoxStride updates itself: use the update button in the app when a new version appears.

## 2. Connect your own AI key (needed once)
VoxStride uses *your* account with an AI service, so the cost is yours and nothing is shared. Open **Settings** and paste a key for at least one:
- **Google Gemini** (a key from Google AI Studio). Needed for Gemini live conversation.
- **OpenAI** (a key from platform.openai.com). Needed for OpenAI live conversation.
- **Ollama** (optional, runs a model on your own PC or another PC; classic voice only, no live conversation).

Tip: set a monthly spending limit on the key's account first. Keys are stored in Windows' protected storage on your PC and are never written to logs.

## 3. Talk to it
- Press the **mic button** and speak, or type in the bar. With "Use live conversation" on, it talks like a person: no "proceed" needed, and it just does clear requests.
- Anything that can't be undone (deleting, sending, paying, shutting down) is always confirmed first by a spoken "yes" or a click.

## 4. Things worth trying
- "Open Notepad and write a short thank-you note."
- "How much free space do I have on C?"
- "Close Chrome." / "Close all my apps." (it asks once before closing everything)
- "Clean my temporary files every day at 7 PM." (it asks for the time if you leave it out, asks one yes, then does it by itself in your own time zone; say "pause" or "delete" that routine to stop it)
- "Make a list of my routines."
- "Search the web for today's weather in my city and put it in an Excel sheet."
- Drawing in Paint, moving the character around the screen, changing the voice in Settings.

## 5. When something goes wrong
1. Say what you asked and what happened (or didn't).
2. In Settings click **Save diagnostics report**. It creates a zip with logs and a summary of your settings. It does **not** include keys, audio, screenshots or your files, and your Windows user name and e-mail addresses are replaced. Nothing is sent anywhere; you choose whether to share it.
3. Send both to the person who gave you VoxStride, with the short reference code in the report (like `VS-3F9A2C`).

## Good to know
- Live conversation sends your microphone audio to Gemini or OpenAI while it is on; a banner shows when it is listening. Mute with the mic button.
- Offline speech recognition (no key) is weak with accents; a cloud key makes it far more accurate.
- Nothing runs because of silence, a timeout or a reconnect. It acts on what you say or type.
