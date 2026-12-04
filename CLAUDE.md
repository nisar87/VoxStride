# VoxStride — standing rules for Claude

Full contract: [docs/VoxStride_Master_Implementation_Plan.md](docs/VoxStride_Master_Implementation_Plan.md). Status: [docs/progress.md](docs/progress.md). Traceability: [docs/traceability.md](docs/traceability.md).

## Non-negotiables
- Classic mode: nothing executes before an explicit commit (finish phrase, Proceed button, push-to-talk release or typed Enter). Silence, VAD, timeouts and reconnects never commit.
- Live companion mode (owner decision 2026-11-28, "no proceed, talk like a person"): the user's own transcribed words (or typed text) in that turn authorize the actions they asked for. With no user words, only read-only tools run. Reversible changes go ahead. Irreversible ones (delete/recycle, permanent cleanup, Send/Pay/Submit, form submit, coordinate clicks) still need a spoken "yes" or a click. Silence and reconnects never trigger anything. Context that isn't the user (chat, screen updates) never gets tools; after untrusted content is read, changes are confirmed first (careful mode). See ADR-0013 and its 0.9.1 addendum.
- Full control (owner decision 2026-12-04, ADR-0015): only the owner turns it on, after a warning, for 5 min–8 h; it is never saved. While on, approvals for runs started by the user's own words are answered automatically and logged (Full control log). Still asked even then: anything after untrusted content was read, payments/purchases/transfers, permanent deletion; no user words = read-only.
- Every OS effect goes through `ToolBroker` (auth generation → schema → allowed tool → risk → validation → approval → journal → recheck → execute → verify → journal). Models never authorize anything.
- No arbitrary shell, PowerShell, registry writes, process killing, unrestricted HTTP or script execution tools.
- Deterministic local paths first (`IntentRouter`); cloud reasoning only when needed. Gemini, OpenAI and offline Ollama are interchangeable through `IReasoningProvider` (the Claude provider was removed 2026-12-04, owner request).
- Never claim success without independent verification. Report partial/unverified honestly.
- Never commit secrets, personal data, audio, screenshots or real-user files. Tests use temp/synthetic fixtures only.
- Mark features implemented / verified / partial / not started with evidence. Never report unexecuted tests as passes.

## Build and test
- Windows: `dotnet restore VoxStride.sln`, `dotnet build VoxStride.sln -c Release`, `dotnet test VoxStride.sln -c Release`.
- Cross-platform core only: `dotnet test tests/VoxStride.Tests`.
- Offline sandbox without NuGet: `dotnet run --project tools/LocalTestHarness` (xUnit-compatible shim; CI uses real xUnit).

## Layout
`src/VoxStride.Contracts` (immutable contracts) · `src/VoxStride.Core` (policy, broker, journal, router, voice coordinator, run coordinator, tools) · `src/VoxStride.Providers` (OpenAI/Gemini over HTTPS+SSE) · `src/VoxStride.Windows` (speech, known folders, app catalog, editor, secrets) · `src/VoxStride.Browser` (Playwright/Edge) · `src/VoxStride.Persistence` (SQLite) · `src/VoxStride.Desktop` (WPF app) · `tests/` · `installer/` · `docs/`.

## Workflow
Small, focused commits on `main` (owner-authorized). Never force-push or incur costs without explicit permission.

**Releases:** the owner has given standing permission (2026-11-27) to publish a release after every verified fix, so users get it from the in-app update button. Process: bump `<Version>` in `Directory.Build.props` (must be higher than the last release), add `docs/releases/v<version>.md`, push to `main`, confirm CI is green, then trigger the Release workflow with `gh api -X POST repos/nisar87/VoxStride/actions/workflows/release.yml/dispatches -f ref=main -f 'inputs[version]=<version>'` (tag pushes are blocked by the session proxy). Verify the release has `VoxStride-Setup-<version>-x64.exe` and `SHA256SUMS.txt`.

**User's machine:** never change Windows or app settings on the owner's computer; suggest changes for them to make.
