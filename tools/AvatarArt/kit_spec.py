"""Nova production asset contract: canvas size and landmark guides (fractions of the canvas), shared by the guide
template and kit_check.py. The canvas is portrait 2:3; 1024x1536 is the minimum, 2048x3072 preferred."""
ASPECT = 2 / 3
MIN_SIZE = (1024, 1536)
# fractions of width (x) / height (y)
GUIDES = {
    "head_top_min_y": 0.05,      # nothing above this except empty space (hair top below it)
    "eye_line_y": 0.29,          # line through both pupils
    "pupil_left_x": 0.4275,      # viewer's left pupil
    "pupil_right_x": 0.5725,     # viewer's right pupil  (pupil distance = 14.5 % of width)
    "mouth_y": 0.375,            # centre of closed lips
    "chin_y": 0.42,
    "shoulder_y": 0.53,
    "shoulder_left_x": 0.24, "shoulder_right_x": 0.76,
    "hands_top_y": 0.78, "hands_bottom_y": 0.95,
    "side_margin_x": 0.10,       # keep clear: only hair tips may enter the outer 10 % on each side
}
TOLERANCE = 0.025                # +/- fraction allowed for the eye line, pupils, mouth and chin

# Delivery order. region = where the edit may differ from the master (fractions x0, y0, x1, y1); None = whole image.
FACE_REGION_EYES = (0.33, 0.22, 0.67, 0.33)
FACE_REGION_MOUTH = (0.40, 0.34, 0.60, 0.42)
KIT = [
    # (file, stage, region, what)
    ("nova_master_neutral.png", "N1", None, "approved neutral master"),
    ("nova_eyes_closed.png", "N2", FACE_REGION_EYES, "both eyes gently closed"),
    ("nova_mouth_A.png", "N2", FACE_REGION_MOUTH, "open 'ah'"),
    ("nova_mouth_O.png", "N2", FACE_REGION_MOUTH, "rounded 'oh'"),
    ("nova_mouth_E.png", "N2", FACE_REGION_MOUTH, "spread 'ee'"),
    ("nova_mouth_FV.png", "N2", FACE_REGION_MOUTH, "upper teeth on lower lip"),
    ("nova_mouth_smile_open.png", "N2", FACE_REGION_MOUTH, "open happy smile"),
    ("nova_eyes_wide.png", "N2", (0.30, 0.18, 0.70, 0.33), "eyes wide, brows raised (surprise)"),
    ("nova_concerned.png", "N2", (0.30, 0.18, 0.70, 0.42), "worried brows, soft closed mouth"),
    ("nova_arms_removed.png", "N3", (0.0, 0.50, 1.0, 1.0), "torso with both arms removed and jacket completed"),
    ("nova_hair_back.png", "N3", None, "only the hair behind head and shoulders"),
    ("nova_wave.png", "N3", (0.5, 0.15, 1.0, 1.0), "viewer's-right hand raised, waving"),
    ("nova_thumbs_up.png", "N3", (0.5, 0.40, 1.0, 1.0), "viewer's-right hand thumbs-up at chest height"),
    ("nova_talk_hand.png", "N3", (0.5, 0.45, 1.0, 1.0), "viewer's-right hand open palm in front of chest"),
]
