# Ayaan — ready-to-use image-generation prompts

These follow the method that produced Nova's approved master and kit (ChatGPT image generation, see `art/characters/nova/master/nova_provenance.txt`).

**Attach** both of these to the master request:
- `nova_master_neutral.png`: the style, framing and quality reference;
- `ayaan_positioning_guide.png`: the positions.

Record each generation in `ayaan_provenance.txt`.

## A. Master (stage N1): `ayaan_master_neutral.png`

Attach Nova's master and the guide, then send:

> The first attached image (Nova) is ONLY a reference for rendering style, quality, lighting, camera distance, canvas size and pose. Do not copy her face, hair, colours, outfit, pendant or headphones. The second attached image is a positioning guide (do not draw any of its lines). Create a polished waist-up PNG render of Ayaan, an original character: a friendly man (late 20s to early 30s), warm light-to-medium skin with golden undertones (#F6D4B6 / #E2B08C / #B47A58); a strong, well-defined face with a defined jaw; short, neat, cropped near-black hair with a soft dark-brown sheen (#4A423E → #0C0A09), tidy, slightly textured on top; thick, straight, dark brows (#1E1A18); warm brown eyes (#9A6A3E / #5A3A1E); modern rectangular glasses with thin brushed-silver frames and clear, untinted lenses (no glare over the irises; the eyes fully visible through them); light, even stubble along the jaw and upper lip. Ayaan wears a fitted teal knit cardigan (#38BFAE / #1C857A / #0E4A44) with thin warm-gold piping (#FFD98A) on the front edges and cuffs, over a crisp white V-neck collar or T-shirt, and classic over-ear headphones with brushed silver metal and dark cushions, resting on his head, with a small, subtle, tone-on-tone VoxStride "V" emblem on the outer side of each ear cup (as on Nova's headphones; understated, not a logo badge). Expression: a calm, attentive, faintly warm closed-mouth smile, lips closed and together, no teeth, eyes open and looking straight at the viewer. Pose: standing straight and centred, facing the viewer, shoulders level and relaxed, both arms down with the hands resting loosely together in front of the waist, all ten fingers correct. Framing: the same 1024×1536 portrait canvas and camera distance as the attached Nova image — top of the hair a little below the top edge, eyes at about one third of the height, the body cut around the hips at the bottom edge, empty margins on both sides. Style: polished, high-end semi-realistic 3D character render, exactly the same rendering style, quality, lighting, camera distance and pose as the attached Nova reference: soft clean studio key light from the front-left, gentle fill, subtle rim light, realistic skin texture with soft subsurface glow, detailed glossy eyes with catchlights, individually rendered hair strands with soft sheen, crisp fabric texture. Transparent background. No text, logos, props, frames, glow, sparkles, floor or shadow; the only mark is the small V emblem on the headphones. The result must match the premium semi-realistic quality of the attached Nova reference (rendering style, lighting, skin, eye and hair detail) while being clearly a different person.

**If the first result is close but not right**, edit it rather than regenerating, and change one thing at a time. For example:
- "Keep everything identical, but move the whole character down so the top of the hair is below y = 77."
- "Keep everything identical, but make both hands fully visible resting together in front of the waist."

## B. Avoid (paste at the end of the master prompt, or send as a follow-up correction)

> Do not copy Nova's face, violet hair, violet eyes, pearl-white jacket, amethyst pendant or her violet-and-silver headphones; no cartoon or flat vector look; no anime; no exaggerated proportions; no extra or missing fingers; no hands hidden behind the back or in pockets; no crossed arms; no tilted head; no open mouth or visible teeth; no squint; no heavy make-up; no tinted, mirrored or glare-covered lenses; no thick frames hiding the eyes or brows; no background, gradient, vignette, floor, reflection or drop shadow; no text, watermark, logo or UI (the only mark is the small tone-on-tone V emblem on the headphones); no cropping of the head, hair or hands; no upscaling.

## C. Face kit (stage N2): only after the master is approved

Every file is an **edit of the approved master** (attach it; never a previous edit). Start every prompt with:

> Edit this exact image of Ayaan. Change ONLY [the eyes / the mouth / the eyebrows / the named arm] as described below, inside the area around them. Keep everything else pixel-identical: the same 1024×1536 canvas and framing, the same face shape, skin, eye colour, lip shape and colour, hair, glasses and headphones, clothes, lighting and transparent background. Do not redraw, restyle, move, resize or crop anything else. Ayaan must remain exactly the same person.

Then add the file's own ending:

| # | File | Change only | Prompt ending |
|---|---|---|---|
| 1 | `ayaan_eyes_closed.png` | the eyes | "Both eyes gently closed as in a natural, relaxed blink. The upper eyelids come down smoothly with the same skin tone; the lashes rest along the closed lid line, curving slightly downward. No squint, no creases, no make-up change. Eyebrows and glasses frames exactly unchanged. The glasses frames stay exactly unchanged; only the eyes and eyebrows behind the clear lenses change." |
| 2 | `ayaan_mouth_A.png` | the mouth | "The mouth open as when saying 'ah' in calm conversation (not shouting): the jaw lowered a little, the lower lip about 18–22 px below its current position, the lower edge of the upper front teeth just visible, the tongue resting low and soft pink, the inside of the mouth a warm dark red (never black). Same lip shape, colour and width. The stubble stays exactly as it is. The chin, the jaw line and the skin below the lower lip stay exactly as they are (only the jaw may drop a few pixels for A and O)." |
| 3 | `ayaan_mouth_O.png` | the mouth | "Lips softly rounded and pushed slightly forward as when saying 'oh': a small, round opening about 60 % of the mouth's current width, the mouth corners drawn in (no lip line continuing to the old corners), a hint of tongue, the inside warm dark red; no teeth, or only a hint of the upper teeth. The stubble stays exactly as it is. The chin, the jaw line and the skin below the lower lip stay exactly as they are (only the jaw may drop a few pixels for A and O)." |
| 4 | `ayaan_mouth_E.png` | the mouth | "Lips spread as when saying 'ee': a narrow opening across the mouth with the upper and lower front teeth visible and nearly together, separate natural teeth (not one white strip), corners slightly wider. Natural, not a grin. The stubble stays exactly as it is. The chin, the jaw line and the skin below the lower lip stay exactly as they are (only the jaw may drop a few pixels for A and O)." |
| 5 | `ayaan_mouth_FV.png` | the mouth | "As when saying 'f': the lower lip rolled slightly inward and up so the upper front teeth rest on it; the upper teeth clearly visible, the lower teeth hidden; lips otherwise relaxed. The stubble stays exactly as it is. The chin, the jaw line and the skin below the lower lip stay exactly as they are (only the jaw may drop a few pixels for A and O)." |
| 6 | `ayaan_mouth_smile_open.png` | the mouth | "A warm, open, happy smile, as when laughing gently: the upper teeth visible as separate natural teeth, the mouth corners clearly raised and wider than for 'ee', the cheeks lifted very slightly. The eyes stay exactly as they are. The stubble stays exactly as it is. The chin, the jaw line and the skin below the lower lip stay exactly as they are (only the jaw may drop a few pixels for A and O)." |
| 7 | `ayaan_eyes_wide.png` | the eyes and eyebrows | "Pleasant surprise: both eyes opened a little wider so the full round iris shows, with a little white above it; both eyebrows raised evenly above the unchanged glasses frames. Same eye colour and lashes. The mouth stays exactly unchanged. The glasses frames stay exactly unchanged; only the eyes and eyebrows behind the clear lenses change." |
| 8 | `ayaan_concerned.png` | the eyebrows and mouth | "A gentle, caring concerned expression: the inner ends of both eyebrows raised slightly and drawn a little together; the lips closed and relaxed with the corners a touch lower. Kind and warm, not sad or angry. The eyes themselves stay unchanged. The stubble stays exactly as it is. The glasses frames stay exactly unchanged; only the eyes and eyebrows behind the clear lenses change." |

## D. Body kit (stage N3): after the face kit looks right

Same opening paragraph, with "the named arm" or "everything except the back hair" as the area:

| # | File | Change only | Prompt ending |
|---|---|---|---|
| 1 | `ayaan_arms_removed.png` | the arms | "Remove both arms and hands completely, as if hidden; complete the cardigan and torso naturally where the arms were, keeping the shoulders, seams and lighting consistent. Head, hair and everything else identical." |
| 2 | `ayaan_hair_back.png` | everything except the back hair | "Show ONLY the part of the hair that is behind the head, neck and shoulders, completed naturally where the head and body hid it, on a transparent background; remove the face, head, front hair, neck, body and glasses and headphones. Same position, size, colour and lighting. Short hair: this may be a small piece." |
| 3 | `ayaan_wave.png` | the viewer's-right arm | "Raise the arm on the right side of the picture (the character's left arm) in a friendly wave: hand open beside the head at about ear height, palm facing the viewer, fingers relaxed and slightly spread, all five fingers correct. The other arm, head, face and body unchanged." |
| 4 | `ayaan_thumbs_up.png` | the viewer's-right arm | "The arm on the right side of the picture (the character's left arm) bent with a clear thumbs-up at chest height in front of the body, all fingers correct." |
| 5 | `ayaan_talk_hand.png` | the viewer's-right arm | "The arm on the right side of the picture (the character's left arm) bent with the open hand in front of the chest, palm up, as when explaining something in conversation." |

## E. Compositing (as for Nova's blink and mouths)

1. Generate the edit, or a source sheet with the feature, from the approved master.
2. Take only the changed feature. Map it onto the master's landmarks with an affine fit, match the skin colour locally (Lab), and feather it **inside the edit area only**.
3. Keep the full 1024 × 1536 canvas, the original alpha channel and every pixel outside the area identical to the master.
4. Record the source, generation ID, mapping and changed-pixel count in the provenance file.

`charkit check --profile ayaan` then confirms that nothing outside the area changed.
