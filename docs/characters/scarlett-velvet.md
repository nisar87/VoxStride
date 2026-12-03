# Scarlett Velvet: persona, voice and body-language configuration

Eighth official VoxStride Signature character (owner, 4 December 2026). Everything below is data in
`src/VoxStride.Desktop/Assets/Interactive3D/scarlett-velvet/character.json` ("persona" block), read by the shared
character code; there is no Scarlett-specific code path.

## Identity

| | |
|---|---|
| Model | `art/characters3d/scarlett-velvet/source/Scarlett_Velvet.vrm` (supplied, unchanged; see its PROVENANCE.md) |
| Gender | Female (adult, fictional) |
| Default Conversation Style | Bold |
| Default movement | Active (the user's global movement level; style and movement are independent) |
| Behaviour profile | `flirtatious`: graceful waves, head tilts, hand-to-chin, glances, the odd dance; no idle winks or kisses |

## Voices per provider (recommendation; the user may pick any voice, remembered per character)

| Provider | Voice | How the delivery is steered | Extra calls / latency |
|---|---|---|---|
| Gemini Live (real-time) | Despina ("smooth") | Delivery sentence added to the session's system instruction | None (same session) |
| Gemini TTS (Classic spoken replies) | Despina | Natural-language direction before the words, as Gemini TTS documents | None (same request) |
| OpenAI TTS (gpt-4o-mini-tts) | coral | `instructions` field (voice, tone, delivery) | None (same request) |
| Windows voice (fallback) | Windows' own voice | No prosody control used (no pitch tricks) | None |

The direction asks for a soft, warm, alluring, confident and playful feminine voice, melodic and expressive, with light
teasing and natural soft laughter, at a natural pace, and explicitly no whispering, dragging or robotic delivery.
Professional style switches every provider to a warm, neutral, clear delivery.

**Not verified:** no live audio was produced in development or CI (no keys, no speakers). How these directions sound
must be checked by the owner with real Gemini/OpenAI keys.

## Conversation Style

Appearance › "Scarlett's style" and the character's right-click menu › Conversation style: Charming, Flirty, Bold
(default), Professional; plus "Affectionate names" on/off. Saved per character, applied at once: spoken replies get the
new delivery immediately; a running live conversation restarts with the new instructions (if work or a sentence is in
progress, at the next idle moment).

The persona text is the owner's personality instructions plus a style line, the nickname rule, the boundaries, and the
rule that documents, emails, files and tool arguments stay plain. Professional replaces it with a short
no-flirting instruction. Other characters never receive any of it: the instructions are rebuilt from the active
character every time.

Classic mode: the persona is appended to the assistant instructions only while Scarlett is active (about 2,800
characters ≈ 700 tokens per request; nothing for other characters).

## Body language (local, no AI calls)

| Situation | Reaction | Gate |
|---|---|---|
| Compliment from the user | smile, blush glow; head tilt, or (Flirty/Bold) hand to heart or a wink | style > Professional |
| Her reply uses an affectionate name | occasional wink (left or right eye) | 25 s cooldown |
| Joke / laughter | giggle with shoulder movement | as all characters |
| Verified task success | celebration; every third success (Flirty/Bold) a wink | expressive budget |
| Goodbye (Bold) | blown kiss (50 %) or an elegant wave | 120 s cooldown |
| Failure | concerned face, shrug, then normal | as all characters |
| Professional | no winks, hearts, heart hands, hand-to-heart or blown kisses | always |

Winks use the model's own `blinkLeft`/`blinkRight`. Blushing is shown as a warmer, slightly brighter glow on the
luminous parts (the model has no blush shape); never while muted.

## Status

Muted: all glowing parts turn red **and** a crossed-microphone symbol appears (because her normal glow is already pink).
The same symbol now also appears for Zara, Sage and Rehan, whose glows are pink/rose too; Nova, Ayaan, Kai and Vela keep
the red face only. Not connected: amber badge. Unmuted / connected: original colours.
