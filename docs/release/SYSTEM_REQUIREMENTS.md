# System requirements (draft; only measured or declared facts)

## Declared by the build (not measurements)

| Item | Value | Source |
|---|---|---|
| Windows | Windows 10 version 2004 (build 19041) or later, 64-bit (x64) | `installer/VoxStride.iss` `MinVersion=10.0.19041`, `ArchitecturesAllowed=x64compatible` |
| Rights | Standard user; no administrator rights | `PrivilegesRequired=lowest` |
| Runtime | Included (self-contained .NET 10) | `ci.yml` publish `--self-contained true` |
| Browser features | Microsoft Edge installed (VoxStride's own browser window and private reader use the installed Edge); the extension needs Chrome/Edge 116+ | `VoxStride.Browser.csproj`, `extension/manifest.json` `minimum_chrome_version` |
| AI features | The user's own API key for OpenAI or Gemini, or a local Ollama server; live conversation needs a Gemini or an OpenAI key | `ProviderKind`, Settings › Reasoning providers |
| Voice | A microphone; Windows speech recognizer for the chosen language for offline speech | Settings › Voice |
| Network | Internet for cloud AI, cloud speech, updates and web features; offline: local commands, Windows speech, Ollama | Privacy doc section 2 |

## Measured (CI, GitHub-hosted runner)

Environment: GitHub `windows-latest` runner, image `windows-2025-vs2026` 20261123.321.1, Windows NT 10.0.26100,
4 logical cores, no GPU (Cinematic renders on WARP software), no microphone. Run **46516794316**, job 142194461619,
commit `96b2e39` (2026-11-30), all jobs green.

| Measurement | Value |
|---|---|
| Installer size | 88 773 335 bytes |
| Silent install time | 12 s |
| Headless smoke test start-up | 293.6 ms, working set 75.75 MB |
| Idle, first run (setup wizard and Control Center open), 60 s | CPU 1.05 %, working set 179.6 MB, private 71.3 MB (gate < 180 MB: marginal) |
| Idle after setup, companion visible, 60 s | CPU 0.92 %, working set 146.3 MB, private 52.1 MB |
| Companion idle 30 s, Classic | CPU 0.38 %, WS 133.3 MB, private 47.7 MB |
| Premium | CPU 0.53 %, WS 138.7 MB, private 53.9 MB |
| Cinematic (WARP software rendering) | CPU 10.51 %, WS 237.6 MB, private 144.4 MB |
| Artistic | CPU 2.68 %, WS 263.8 MB, private 181.6 MB |

## Not measured (do not publish numbers for these yet)

Installed disk size; minimum RAM/CPU for acceptable responsiveness; real GPU use in Cinematic/Artistic (OV-05);
behaviour on Windows 10 (CI runs only Windows Server 2025 / build 26100); ARM64 (not built); multi-monitor and DPI
(OV-04); network bandwidth of live voice; latency on a real PC with a real provider (OV-01, OV-02).
A suggested public minimum must wait for the owner's own PC measurements.
