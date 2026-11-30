# Troubleshooting (draft)

Never turn off Windows Defender, SmartScreen or antivirus to run VoxStride. If something is blocked, download the
installer again from the official Releases page and compare its SHA-256 with `SHA256SUMS.txt` (PowerShell:
`Get-FileHash .\VoxStride-Setup-<version>-x64.exe -Algorithm SHA256`).

| Problem | What to check |
|---|---|
| Windows shows "Windows protected your PC / unknown publisher" | Expected today: the installer is not code-signed. Only continue if the file came from the official GitHub Releases page and its SHA-256 matches `SHA256SUMS.txt`. |
| It does not hear me | Privacy page: microphone allowed in VoxStride. Windows Settings › Privacy & security › Microphone: "Let desktop apps access your microphone" on. Voice page: the right microphone selected. If "Release the microphone while Teams/Zoom use it" is on, VoxStride waits while a call app uses the mic. |
| It understands me poorly (accent, Urdu/English mix) | Voice page: cloud speech recognition (needs an OpenAI or Gemini key; sends your voice while you give an instruction). Offline Windows speech needs the Windows speech language installed. |
| Live conversation does not start | Needs a Gemini key (Reasoning providers), Live mode on, microphone allowed. After 20 quiet minutes it pauses to save usage; click the mic or say its name. |
| "Daily budget reached" / stops after many steps | Budget settings: tokens per run, daily tokens, max steps, max run time. |
| AI provider errors (unauthorized, rate limited) | Reasoning providers › Test the key. Check the provider account's quota and billing on the provider's site. |
| An action was "not confirmed" | VoxStride could not check the effect afterwards; look at the result yourself. History shows each step. Files: use "undo" for moves/organising; deleted items are in the Recycle Bin. |
| It refuses a folder | Permissions page: add the folder to allowed folders. Network, hidden and system folders are never allowed. |
| It will not touch an app or site | Permissions page: blocked apps/sites. Sign-in, UAC and security screens and VoxStride's own window are never controlled. |
| Browser extension does nothing | Install it from `%LOCALAPPDATA%\Programs\VoxStride\browser-extension` (Settings › Browser explains), grant the site in the extension popup, keep version 1.2.0 or newer. |
| Update check fails | Needs internet access to `api.github.com` and `github.com`. A failed download or checksum mismatch never installs anything; your current version stays. To go back to an older version, uninstall (keep your data) and run the older installer from Releases. |
| Characters look slow or use a lot of CPU | Appearance: Classic or Premium mode; Cinematic quality "economy"; Reduced motion. |
| Need help from support | Diagnostics page › Save diagnostics report. It contains no API keys, audio or files, but it does contain your Windows user name in folder paths, folder names and window titles: review before sending. |
| Remove everything | Uninstall from Windows Settings › Apps and answer "Yes" to remove settings, history, browser profile and saved keys. A silent (scripted) uninstall removes them without asking. |
