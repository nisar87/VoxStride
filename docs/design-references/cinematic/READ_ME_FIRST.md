# VoxStride | Cinematic Intelligence Edition

## How to use this reference pack

This pack contains 20 PNG references (10 original AI-generated concept boards and 10 native-resolution detail crops) plus the master implementation prompt and this guide. It was commissioned as a visual target for the next VoxStride upgrade, following the Living Intelligence transformation.

**Start with `VoxStride_Cinematic_Intelligence_Master_Prompt.md`.** Give Claude the entire extracted folder alongside that prompt. Put the files in an accessible workspace directory, such as `docs/design-references/cinematic/`, if appropriate under your repository's asset-size policy. The ZIP is not an application build.

These are aspirational concept images, not production 3D models, layered artwork, executable UIs, or evidence that the software is already implemented. The crops repeat selected details from the full concept boards for easier reference. Several boards are deliberately promotional and exaggerate lighting, transparency and decorative flourishes; translate those qualities into usable Windows interfaces. Generated text, logos, names, mock account tiers, clocks, weather, charts, tasks, feature labels and status indicators are examples only. Do not invent functionality, accounts, telemetry, or statuses to match them. Preserve the actual VoxStride brand and existing six character identities. The male board's "Alex" label is a placeholder for artistic direction, not a request to rename a character or add a seventh one. Character faces, clothing and silhouettes are concepts, not an exact mandatory likeness. Maintain a mature, friendly, professional wardrobe and personality. Do not use image text as a source of technical facts.

## Reference index

| File | What it establishes |
|---|---|
| 00_Product_Vision/05_Unified_Product_Experience.png | The coordinated character and software visual language, with both light and dark experiences. |
| 00_Product_Vision/09_Visual_Atmosphere_and_Style_Study.png | Glossy surfaces, lighting, visual depth and atmosphere; a mood board, not literal screen layouts. |
| 00_Product_Vision/10_Desktop_and_Control_Center_Overview.png | How the character, floating companion, navigation, conversation and settings can belong to one visual identity. |
| 01_Character_Design/01_Nova_Cinematic_Hero.png | The flagship facial quality, expressive eyes, refined hair, headset and material detail. |
| 01_Character_Design/02_Male_Character_Direction.png | A distinct, sophisticated male companion direction; ignore the placeholder name and branding. |
| 01_Character_Design/03_Nova_3D_Turnaround_and_Materials.png | Three-dimensional silhouette, full body, profile and material-detail targets; not an orthographic engineering drawing. |
| 01_Character_Design/11_Premium_Illustrated_Style_Detail.png | The owner's preferred advanced-vector-inspired illustrated mode; depth and elegant shading, not flat geometry. |
| 02_Expressions_and_Animations/04_Expressions_Gestures_and_Key_Poses.png | Character states, facial acting, hand gestures, and a reference sequence for greeting. |
| 02_Expressions_and_Animations/12_Facial_Expressions_Detail.png | Variation and natural expression quality. |
| 02_Expressions_and_Animations/13_Hand_Gestures_Detail.png | Articulated gestures and natural hand proportions. |
| 02_Expressions_and_Animations/14_Character_States_Detail.png | Distinct idle, listening, speaking, processing, working and relaxed states. |
| 03_Floating_Companion/15_Voice_Interaction_Bar_Detail.png | A refined glossy microphone capsule with audio-driven feedback. |
| 03_Floating_Companion/16_Conversation_and_Task_Feedback_Detail.png | Contextual cards; all displayed statuses must come from real application state. |
| 03_Floating_Companion/17_Transparent_Desktop_Concept_Detail.png | A character appearing directly on the desktop without an opaque rectangular panel. |
| 04_Control_Center/08_Pearl_Control_Center_Concept.png | Pearl light theme, character-led hierarchy, glossy materials and spacious navigation. |
| 04_Control_Center/18_Aurora_Dashboard_Detail.png | Dark signature theme direction and hierarchy. |
| 04_Control_Center/19_Companion_Studio_Detail.png | Interactive character stage and well-organized customization. |
| 04_Control_Center/20_Settings_and_Theme_Selector_Detail.png | Themes, well-grouped settings, polished switches and sliders. |
| 05_Design_System/06_Visual_Design_System.png | A coordinated palette, type scale, glass surfaces, icons, components and voice effects. |
| 05_Design_System/07_Material_and_Component_Study.png | Surface finish, control treatments, restrained depth and the pearl/violet/silver family. |

## Design requirements when translating the images into code

- Target professional, stylized, adult character artwork with convincing volume and emotional expressiveness. True 3D must actually render rigged geometry; the reference images cannot supply the mesh or rig. Do not turn the concept art into a static picture and call it 3D.
- Premium illustration can be vector, painted or hybrid layered artwork, so long as it is animation-ready and materially more refined than a basic cartoon. It is not a substitute for the mandatory real-time 3D prototype.
- The companion's expression, pose and mouth animation must respond to actual application state and played audio. Natural movement, not a static expression sheet, is the goal.
- Aim for a distinctive Violet / Lavender / Pearl / Silver / Obsidian material family, with a limited luminous accent. The artwork's exact color codes and inconsistent logos are not binding. Choose one real design system and apply it consistently.
- Suggested implementation tokens (starting points, subject to contrast testing): accent `#7547E8`, light background `#F7F5FC`, light text `#241D36`, dark background `#171421`, dark surface `#242036`, dark text `#F4F1FA`, muted accent `#A88AF0`. Use semantic success/warning/error colors independently of the decorative palette. Aim for readable text contrast of 4.5:1 for normal text and 3:1 for large text and relevant controls. Never put important text over uncontrolled busy backgrounds.
- Use clear navigation, well-sized controls, generous spacing, restrained gloss, layered depth, and real motion. Decorative sparkles, glows and elaborate environments are not mandatory and must not overwhelm a work desktop. Use real data and actual features only.
- Preserve the user's existing Classic 2D characters, conversation behavior, permissions, settings and tool reliability. Ensure the 3D renderer and premium UI can fall back safely. Do not weaken security or claim untested behavior.
- Compare actual runtime screenshots to the concept boards at desktop display size, at common DPI settings, and in both light and dark themes. Record side-by-side comparisons and specific visual differences. Test motion with a recording or frame sequence, not just a still image.

## Completion evidence

The master prompt defines the actual implementation and verification gates. An artistic concept is not a functional deliverable. Distinguish screenshots of the running build from concept art, measured CI results from hardware results, and complete functionality from blocked work.
