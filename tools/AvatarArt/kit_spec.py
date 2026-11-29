"""Character art-kit profiles. Every character (Nova first) is described by tools/AvatarArt/characters/<id>.json:
canvas aspect and sizes, landmark guides (fractions of the canvas), the staged list of kit files with the area each edit
may change, and how each edit becomes a rig variant. kit_check.py, kit_build.py, make_guide.py and kit_qa.py read the
profile, so a new character needs a new profile (start from `charkit.py new-profile`), not new code.

Module-level ASPECT/MIN_SIZE/GUIDES/TOLERANCE/KIT keep the Nova values for older callers."""
import json, os

HERE = os.path.dirname(os.path.abspath(__file__))


class Profile:
    def __init__(self, data, path=None):
        self.data, self.path = data, path
        self.id = data["id"]
        self.prefix = data.get("filePrefix", self.id)
        a = data["canvas"]["aspect"]
        self.aspect = a[0] / a[1]
        self.min_size = tuple(data["canvas"]["minSize"])
        self.runtime_height = data["canvas"].get("runtimeHeight", 1536)
        self.guides = data["guides"]
        self.tolerance = data.get("tolerance", 0.025)

    def file(self, suffix):
        return f"{self.prefix}_{suffix}.png"

    @property
    def master(self):
        return self.file("master_neutral")

    @property
    def kit(self):
        """[(file, stage, region or None, what)] in delivery order."""
        return [(self.file(k["suffix"]), k["stage"], tuple(k["region"]) if k.get("region") else None, k["what"]) for k in self.data["kit"]]

    @property
    def variants(self):
        """[(file, part id, parameter, feature keys, draw order)] for kit_build."""
        return [(self.file(v["suffix"]), v["part"], v["param"], v["features"], v["drawOrder"]) for v in self.data["variants"]]


def load_profile(name_or_path="nova"):
    path = name_or_path if name_or_path.endswith(".json") else os.path.join(HERE, "characters", name_or_path + ".json")
    with open(path) as f:
        data = json.load(f)
    for key in ("id", "canvas", "guides", "kit", "variants"):
        if key not in data:
            raise ValueError(f"profile {path}: missing '{key}'")
    if not data["id"].replace("-", "").isalnum() or data["id"] != data["id"].lower():
        raise ValueError(f"profile {path}: id must be lower-case letters, digits and '-'")
    return Profile(data, path)


_nova = load_profile("nova")
ASPECT, MIN_SIZE, GUIDES, TOLERANCE = _nova.aspect, _nova.min_size, _nova.guides, _nova.tolerance
KIT = _nova.kit
FACE_REGION_EYES = tuple(next(k["region"] for k in _nova.data["kit"] if k["suffix"] == "eyes_closed"))
FACE_REGION_MOUTH = tuple(next(k["region"] for k in _nova.data["kit"] if k["suffix"] == "mouth_A"))
