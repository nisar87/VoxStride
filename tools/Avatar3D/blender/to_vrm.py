"""Turns the Blender glTF export (MPFB 'game_engine' rig, ARKit + Meta viseme shape keys) into a VRM 1.0 file:
humanoid bone map, VRM expressions built from the face units, look-at by expression, licence meta.
Usage: python3 to_vrm.py character.glb character.json out.vrm"""
import sys, json
sys.path.insert(0, __file__.rsplit('/', 1)[0] + '/..')
from glbwrite import GlbEditor
src, spec_path, dst = sys.argv[1:4]
spec = json.load(open(spec_path))
e = GlbEditor(src); j = e.j
names = {n.get('name'): i for i, n in enumerate(j['nodes'])}
BONES = {'hips': 'pelvis', 'spine': 'spine_01', 'chest': 'spine_02', 'upperChest': 'spine_03', 'neck': 'neck_01', 'head': 'head'}
for s, x in (('left', 'l'), ('right', 'r')):
    BONES |= {f'{s}Shoulder': f'clavicle_{x}', f'{s}UpperArm': f'upperarm_{x}', f'{s}LowerArm': f'lowerarm_{x}', f'{s}Hand': f'hand_{x}',
              f'{s}UpperLeg': f'thigh_{x}', f'{s}LowerLeg': f'calf_{x}', f'{s}Foot': f'foot_{x}', f'{s}Toes': f'ball_{x}',
              f'{s}ThumbMetacarpal': f'thumb_01_{x}', f'{s}ThumbProximal': f'thumb_02_{x}', f'{s}ThumbDistal': f'thumb_03_{x}'}
    for f, g in (('Index', 'index'), ('Middle', 'middle'), ('Ring', 'ring'), ('Little', 'pinky')):
        BONES |= {f'{s}{f}Proximal': f'{g}_01_{x}', f'{s}{f}Intermediate': f'{g}_02_{x}', f'{s}{f}Distal': f'{g}_03_{x}'}
human = {k: {'node': names[v]} for k, v in BONES.items() if v in names}
missing = [k for k, v in BONES.items() if v not in names]
print('humanoid bones', len(human), 'missing', missing)
# face shapes per mesh node
shape_nodes = []
for ni, n in enumerate(j['nodes']):
    if 'mesh' not in n: continue
    tn = j['meshes'][n['mesh']].get('extras', {}).get('targetNames', [])
    if tn: shape_nodes.append((ni, tn))
def binds(weights):
    out = []
    for ni, tn in shape_nodes:
        for name, w in weights.items():
            if name in tn: out.append({'node': ni, 'index': tn.index(name), 'weight': w})
    return out
X = {
    'happy': {'mouthSmileLeft': 0.9, 'mouthSmileRight': 0.9, 'cheekSquintLeft': 0.5, 'cheekSquintRight': 0.5, 'eyeSquintLeft': 0.35, 'eyeSquintRight': 0.35},
    'sad': {'mouthFrownLeft': 0.8, 'mouthFrownRight': 0.8, 'browInnerUp': 0.7, 'mouthPressLeft': 0.2, 'mouthPressRight': 0.2},
    'angry': {'browDownLeft': 0.8, 'browDownRight': 0.8, 'mouthPressLeft': 0.4, 'mouthPressRight': 0.4, 'noseSneerLeft': 0.3, 'noseSneerRight': 0.3},
    'relaxed': {'mouthSmileLeft': 0.35, 'mouthSmileRight': 0.35, 'eyeSquintLeft': 0.25, 'eyeSquintRight': 0.25},
    'surprised': {'browInnerUp': 0.8, 'browOuterUpLeft': 0.8, 'browOuterUpRight': 0.8, 'eyeWideLeft': 0.7, 'eyeWideRight': 0.7, 'jawOpen': 0.35},
    'aa': {'viseme_aa': 1.0}, 'ih': {'viseme_I': 1.0}, 'ou': {'viseme_U': 1.0}, 'ee': {'viseme_E': 1.0}, 'oh': {'viseme_O': 1.0},
    'blink': {'eyeBlinkLeft': 1, 'eyeBlinkRight': 1}, 'blinkLeft': {'eyeBlinkLeft': 1}, 'blinkRight': {'eyeBlinkRight': 1},
    'lookUp': {'eyeLookUpLeft': 1, 'eyeLookUpRight': 1}, 'lookDown': {'eyeLookDownLeft': 1, 'eyeLookDownRight': 1},
    'lookLeft': {'eyeLookOutLeft': 1, 'eyeLookInRight': 1}, 'lookRight': {'eyeLookInLeft': 1, 'eyeLookOutRight': 1},
}
preset = {}
for name, w in X.items():
    b = binds(w)
    if b: preset[name] = {'morphTargetBinds': b, 'isBinary': False, 'overrideBlink': 'block' if name in ('happy', 'surprised') else 'none', 'overrideLookAt': 'none', 'overrideMouth': 'none'}
print('expressions', sorted(preset))
j.setdefault('extensionsUsed', []); j['extensionsUsed'] = sorted(set(j['extensionsUsed']) | {'VRMC_vrm'})
j.setdefault('extensions', {})['VRMC_vrm'] = {
    'specVersion': '1.0',
    'meta': {'name': spec['name'], 'version': spec.get('version', '1'), 'authors': ['VoxStride (built from CC0 MakeHuman/MPFB assets)'],
             'copyrightInformation': 'Built from CC0 MakeHuman community assets; VoxStride modifications CC0', 'licenseUrl': 'https://vrm.dev/licenses/1.0/',
             'avatarPermission': 'everyone', 'allowExcessivelyViolentUsage': False, 'allowExcessivelySexualUsage': False, 'commercialUsage': 'corporation',
             'allowPoliticalOrReligiousUsage': False, 'allowAntisocialOrHateUsage': False, 'creditNotation': 'unnecessary', 'allowRedistribution': True,
             'modification': 'allowModificationRedistribution', 'otherLicenseUrl': 'https://creativecommons.org/publicdomain/zero/1.0/'},
    'humanoid': {'humanBones': human},
    'expressions': {'preset': preset},
    'lookAt': {'type': 'expression', 'offsetFromHeadBone': [0, 0.06, 0], 'rangeMapHorizontalInner': {'inputMaxValue': 90, 'outputScale': 1}, 'rangeMapHorizontalOuter': {'inputMaxValue': 90, 'outputScale': 1}, 'rangeMapVerticalDown': {'inputMaxValue': 90, 'outputScale': 1}, 'rangeMapVerticalUp': {'inputMaxValue': 90, 'outputScale': 1}},
}
# glTF alpha for hair/brows/lashes: alpha-tested cards
for m in j['materials']:
    n = m.get('name', '').lower()
    role = 'skin' if any(k in n for k in ('skin', 'lips')) else 'eye' if n.startswith('nova_eye') or 'high-poly' in n else 'hair' if ('hair' in n and 'cap' not in n) else None
    if role: m.setdefault('extras', {}).setdefault('voxstride', {})['shading'] = role
    if any(k in n for k in ('hair', 'brow', 'lash')) and 'cap' not in n: m['alphaMode'] = 'MASK'; m['alphaCutoff'] = 0.4; m['doubleSided'] = True
for m in j['materials']:
    pbr = m.get('pbrMetallicRoughness', {})
    print('material', m.get('name'), m.get('alphaMode'), pbr.get('baseColorFactor'), 'texture' if 'baseColorTexture' in pbr else 'no texture')
size = e.save(dst); print(dst, size)
