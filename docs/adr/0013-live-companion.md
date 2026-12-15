# ADR-0013: Live companion — real-time voice with Gemini Live, authorized by the user's own words

- Status: accepted (2026-11-28, owner decision)
- Context: the owner tested 0.7.x and found the request/response voice pipeline impractical. Each step waited for
  the last: transcription took about 3 s per sentence, reasoning about 2.5 s per round, and TTS about 4 s. Saying
  "proceed" felt unnatural. They asked for the experience of a desktop AI companion: an on-screen character you just
  talk to, which talks back, sees the screen when needed, and does tasks ("check the weather in France and put it in
  an Excel sheet") without asking for confirmation.
- Decision:
  - **Transport:** Gemini Live (BidiGenerateContent over WebSocket) with the user's Gemini key.
    - Native audio in and out, input and output transcription, server-side turn detection and barge-in.
    - Google Search grounding, context-window compression, and session resumption on `goAway` or a dropped connection.
    - Model and tool-schema format are tried in order (newest live model first; JSON Schema, then OpenAPI), and the
      working combination is remembered.
  - **Audio:**
    - The microphone stays on the shared `AudioHub` (software gain, no Windows setting changed).
    - Audio is streamed only while local VAD hears speech (with 500 ms pre-roll), and `audioStreamEnd` is sent after
      a pause. Silence isn't uploaded.
    - Replies play through a waveOut stream that stops instantly on interruption.
    - "I use speakers" mode stops sending the mic while VoxStride talks.
  - **Authority (replaces the finish-phrase rule for this mode only):**
    - Every tool call is minted a `RunAuthorization` bound to the transcription of the user's own words in that turn
      (or their typed text).
    - With no user words, only read-only tools are allowed. The model can't act on its own initiative.
    - Every effect still goes through `ToolBroker`: schema, policy, blocked apps and sites, folder scope, journal and
      verification.
  - **Approvals (`LiveApproval`):**
    - Reversible changes the user asked for (moves and renames, which are undoable) go ahead.
    - Irreversible ones still ask once: recycle or delete, permanent cleanup, Send/Pay/Submit presses, form submits
      and coordinate clicks. The user says "yes" or "no", or clicks the bubble or the card.
    - The model never answers for the user.
  - **New tools:**
    - `files_create_document`: a dependency-free xlsx writer, plus csv, txt, md and html. It never overwrites and
      opens the file with its default app.
    - `screen_look`: one picture of the primary monitor, used per the user's choice of Ask each time, Whenever it
      needs to, or Never. It's sent as an untrusted frame and never saved.
    - `memory_remember` / `memory_forget`: facts kept in a local JSON file and given to the companion at session start.
  - **UI:** an original animated character, not copied from any product. It blinks, follows the cursor with its
    eyes, leans in while hearing you, looks up while thinking, moves its mouth with its own voice, and shows its
    state with headset status lights. It has a speech bubble and a talk bar (mic, text, menu), is always on top,
    can be dragged, and resizes with Ctrl + mouse wheel.
  - The classic dictation mode stays for users without a Gemini key.
- Consequences:
  - The conversation feels like a call: about a second to start replying, and you can interrupt it.
  - Gemini Live usage counts against the user's Gemini quota. The free tier has limits.
  - The audio goes to Google under the user's own key.
  - Echo with loud speakers is handled only by the speakers mode, not by acoustic echo cancellation.
- Evidence:
  - `LiveCompanionTests` (actions run without "proceed"; read-only without user words; spoken yes/no; screen frame
    before the tool response; barge-in; VAD gating; mute; resume after goAway; captions).
  - `GeminiLiveCodecTests` (setup, client messages, every server message type).
  - `XlsxTests`, `ScreenLookPolicyTests`, `CompanionMemoryTests`.
  - Live behaviour against Google's service needs the owner's key; it is not exercised in CI.

## Addendum (0.9.0)
- **Context that isn't the user** goes through `LiveCompanion.SendContextAsync`: Twitch chat, Twitch events and
  periodic screen frames. It closes the current turn's authorization, so a tool call it triggers can only read.
  Tested in `LiveCompanionContextTests` and in the CI self-test `twitch-viewers-cannot-act`.
- **Screen comments** use Gemini `proactivity.proactiveAudio`, so the model may stay silent. A frame is sent only
  when the screen changed (SHA-256) and nobody spoke for 15 s. The feature is opt-in and needs screen policy
  "WhenNeeded".
- **Speakers mode:** the echo level is learned only from frames that aren't the user. Barge-in needs 3 consecutive
  frames at 3× the echo level.
- **Offline mode:** an `OllamaProvider` uses /api/chat (tools, NDJSON). Without a Gemini key, the companion window
  mirrors the classic `ConversationCoordinator` states.

## Addendum (0.9.1, after the external audit of 2026-11-28)
The audit showed that "any words in the turn" was too weak an authority: the model chose what the words authorized
(F-02), a context turn could be re-opened by later speech (F-03), and an answer could be taken from words spoken
before the question (F-04/F-05). Changes:
- **Turn ownership is decided when a tool call arrives**, not after waiting. A call that arrives while outside
  context (chat, screen update) is being answered gets no tools at all, not even reading (`context_only`, F-03/F-09).
  If the turn had ended, only a new turn the user is speaking at that moment can supply words.
- **Careful mode.** After untrusted content enters the session (any non-`system_*` read tool, any context), every
  change below High risk is confirmed with the user ("…Shall I go ahead?", voice or click) for that turn and the
  next. After a Gemini web search (`groundingMetadata`), the same applies to every change except
  `files_create_document`, which only creates a new file and never overwrites. High-risk actions were already asked
  by the broker, so they aren't asked twice. With no way to ask, the change is refused (`needs_confirmation`).
- **Answers:** a spoken yes/no counts only if it arrives at least `AnswerGuard` (600 ms) after the question AND the
  microphone heard a new stretch of speech after the question. It is collected separately from the user's turn, so it
  works whether or not the service ends the turn first. A typed yes/no also answers.
- **One authorization per turn**, shared by its tool calls, so a second call no longer revokes the one waiting for a
  yes (F-10).
- **Memory** is given to the model as data, not instructions. Instruction-like or link-carrying "facts" are refused,
  and every save is shown as a caption (F-12).
- Residual risk: within a clean turn, the model can still pick a reversible tool the user didn't intend. Every such
  action is reversible, journaled and shown. Irreversible ones always ask.

## Addendum (2026-12-15, owner live test, not released)

Owner's test of 04:08-04:16 on 15 December, Gemini Live:

- **A task's words cover the whole task.** Gemini Live ends its turn after every tool call, so the model's next step
  arrived as a turn without user words and was refused as read-only (84 refusals). The words that started a task now
  authorize each later step of it until the model answers without a tool call, the user speaks again, outside context
  arrives, or the session stops or reconnects (`LiveCompanion` `_taskSerial`). A model step with no task open is still
  read-only.
- **Careful mode asks only for harmful kinds of change, and once.** After untrusted content, only actions that send,
  submit, delete, close, install, type into an app the user didn't name, open an address the user didn't name, or save to
  memory (and schedules, workflows, background tasks) are confirmed (`CarefulPolicy`, `CarefulExemptions`). "Named" is
  decided from the user's own words: those of the run, or those with which the user had the app opened or focused in the
  last 10 minutes. The companion no longer asks on its own: it marks the call (`ToolRequest.ConfirmFirst`) and the broker
  asks once, with the tool's own card when it has one. Background tasks are unchanged.
- **Follow-up (same day):** a web address counts as named only by the site's own name, the label just before the public
  suffix (`CarefulPolicy.SiteName`: "linkedin" in www.linkedin.com and linkedin.co.uk, "evil" in linkedin.evil.com), never
  by a subdomain or a path. Typing text into a browser window (`ui_type_text`, `ui_set_value`, `dictation_type`) is asked
  after untrusted content even in the browser the user named, like `browser_fill`; its buttons, keys and tabs are not.

