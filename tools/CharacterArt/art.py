"""VoxStride character art: one layered, rigged bust per character.

Every character shares the rig (pivots and layer ids) that CharacterRig.cs and
CompanionMotion use, in a 240x300 drawing:
  head pivot (120,190); shoulders (74,222)/(166,222); elbows 34 below; hands 32
  further; eyes at (98,117)/(142,117); mouth at (120,154).
Layer ids the renderer drives (all optional except head/eyes/mouth/arms):
  hairBack head faceBase blushL blushR eyeL eyeR irisL irisR eyeOpenL eyeOpenR
  eyeHappyL eyeHappyR eyeClosedL eyeClosedR browL browR mouth_<viseme>
  lockL lockR fringe ledL ledR armL armR foreL foreR hand<L|R>_<shape>
"""
from dataclasses import dataclass, field

SH_L, SH_R, SH_Y = 74, 166, 222
EL_Y, HAND_Y = 256, 288
EYE_L, EYE_R, EYE_Y = 98, 142, 117
MOUTH_X, MOUTH_Y = 120, 154
VISEMES = ['rest', 'smile', 'big', 'sad', 'a', 'e', 'o', 'm', 'f', 'laugh', 'yawn']
HANDS = ['relaxed', 'open', 'thumb', 'point', 'fist']

@dataclass
class Look:
    id: str
    name: str
    skin: tuple = ('#FFE9DB', '#F7CDB4', '#DA9C84')   # light, mid, shadow
    skin_line: str = '#B4736A'
    lip: tuple = ('#DE7080', '#B9475B', '#7E2E3E')
    blush: str = '#FF8C9E'
    iris: tuple = ('#D8CCFF', '#8E6CFF', '#3F22A8', '#1B0F5A')
    lash: str = '#1B1236'
    brow: str = '#241B5C'
    brow_shape: str = 'soft'          # soft | straight | arched | thick
    hair: tuple = ('#5A47A8', '#2F2470', '#120D30')   # highlight, mid, deep
    hair_shine: str = '#E2DAFF'
    cloth: tuple = ('#454B82', '#272B52', '#12142A')
    accent: tuple = ('#9AF6FF', '#8A6BFF')
    metal: tuple = ('#FAFBFF', '#A9B0CA', '#EEF0F8', '#5F6584')
    face: str = 'oval'                # oval | soft | strong | heart
    hair_style: str = 'bob'
    outfit: str = 'techjacket'
    accessory: str = 'studio'         # headphone style
    extras: list = field(default_factory=list)   # glasses, freckles, beard, bun-pin...
    lashes: bool = True

def defs(L):
    s1, s2, s3 = L.skin
    h1, h2, h3 = L.hair
    c1, c2, c3 = L.cloth
    a1, a2 = L.accent
    m1, m2, m3, m4 = L.metal
    i1, i2, i3, i4 = L.iris
    l1, l2, _ = L.lip
    return f'''
<radialGradient id="skin" cx="0.42" cy="0.36" r="0.72" fx="0.34" fy="0.28"><stop offset="0" stop-color="{s1}"/><stop offset="0.55" stop-color="{s2}"/><stop offset="1" stop-color="{s3}"/></radialGradient>
<linearGradient id="skinArm" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="{s1}"/><stop offset="0.6" stop-color="{s2}"/><stop offset="1" stop-color="{s3}"/></linearGradient>
<linearGradient id="neck" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="{s3}"/><stop offset="0.55" stop-color="{s2}"/><stop offset="1" stop-color="{s2}"/></linearGradient>
<radialGradient id="hair" cx="0.35" cy="0.22" r="0.9"><stop offset="0" stop-color="{h1}"/><stop offset="0.42" stop-color="{h2}"/><stop offset="1" stop-color="{h3}"/></radialGradient>
<linearGradient id="hairDeep" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="{h2}"/><stop offset="1" stop-color="{h3}"/></linearGradient>
<linearGradient id="hairLock" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="{h1}"/><stop offset="0.5" stop-color="{h2}"/><stop offset="1" stop-color="{h3}"/></linearGradient>
<linearGradient id="shine" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="{L.hair_shine}" stop-opacity="0"/><stop offset="0.5" stop-color="{L.hair_shine}" stop-opacity="0.85"/><stop offset="1" stop-color="{L.hair_shine}" stop-opacity="0"/></linearGradient>
<linearGradient id="cloth" x1="0.1" y1="0" x2="0.9" y2="1"><stop offset="0" stop-color="{c1}"/><stop offset="0.5" stop-color="{c2}"/><stop offset="1" stop-color="{c3}"/></linearGradient>
<linearGradient id="sleeve" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="{c1}"/><stop offset="0.55" stop-color="{c2}"/><stop offset="1" stop-color="{c3}"/></linearGradient>
<linearGradient id="trim" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="{a1}"/><stop offset="1" stop-color="{a2}"/></linearGradient>
<linearGradient id="metal" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="{m1}"/><stop offset="0.3" stop-color="{m2}"/><stop offset="0.55" stop-color="{m3}"/><stop offset="1" stop-color="{m4}"/></linearGradient>
<radialGradient id="cup" cx="0.38" cy="0.3" r="0.75"><stop offset="0" stop-color="#464B6C"/><stop offset="1" stop-color="#0C0E1C"/></radialGradient>
<radialGradient id="glow" cx="0.5" cy="0.5" r="0.5"><stop offset="0" stop-color="{a1}" stop-opacity="0.9"/><stop offset="1" stop-color="{a1}" stop-opacity="0"/></radialGradient>
<radialGradient id="iris" cx="0.5" cy="0.55" r="0.55" fx="0.5" fy="0.78"><stop offset="0" stop-color="{i1}"/><stop offset="0.4" stop-color="{i2}"/><stop offset="0.82" stop-color="{i3}"/><stop offset="1" stop-color="{i4}"/></radialGradient>
<linearGradient id="sclera" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#DCD4EC"/><stop offset="0.4" stop-color="#FFFFFF"/></linearGradient>
<radialGradient id="blush" cx="0.5" cy="0.5" r="0.5"><stop offset="0" stop-color="{L.blush}" stop-opacity="0.55"/><stop offset="1" stop-color="{L.blush}" stop-opacity="0"/></radialGradient>
<linearGradient id="lip" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="{l1}"/><stop offset="1" stop-color="{l2}"/></linearGradient>
<linearGradient id="mouthIn" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#4A1424"/><stop offset="1" stop-color="#7A2A3A"/></linearGradient>
<radialGradient id="tongue" cx="0.5" cy="0.3" r="0.6"><stop offset="0" stop-color="#F08A96"/><stop offset="1" stop-color="#C85466"/></radialGradient>
<filter id="soft" x="-30%" y="-30%" width="160%" height="160%"><feGaussianBlur stdDeviation="2.4"/></filter>
<filter id="soft5" x="-50%" y="-50%" width="200%" height="200%"><feGaussianBlur stdDeviation="5"/></filter>
'''

# ---------------- face ----------------

def face_path(L):
    if L.face == 'strong':
        return 'M71,106 C71,70 93,52 120,52 C147,52 169,70 169,106 C169,134 162,154 146,168 C136,178 104,178 94,168 C78,154 71,134 71,106 Z'
    if L.face == 'heart':
        return 'M71,108 C71,72 93,52 120,52 C147,52 169,72 169,108 C169,132 156,154 134,170 C126,176 114,176 106,170 C84,154 71,132 71,108 Z'
    if L.face == 'soft':
        return 'M70,108 C70,72 93,52 120,52 C147,52 170,72 170,108 C170,138 158,160 140,172 C130,179 110,179 100,172 C82,160 70,138 70,108 Z'
    return 'M71,108 C71,72 93,52 120,52 C147,52 169,72 169,108 C169,134 158,156 138,171 C129,178 111,178 102,171 C82,156 71,134 71,108 Z'

def face_base(L):
    s3 = L.skin[2]
    fp = face_path(L)
    ex = ''
    if 'freckles' in L.extras:
        for x, y in [(86, 132), (91, 136), (95, 131), (82, 136), (154, 132), (149, 136), (145, 131), (158, 136), (89, 140), (151, 140)]:
            ex += f'<circle cx="{x}" cy="{y}" r="0.9" fill="#A8604E" opacity="0.55"/>'
    if 'beard' in L.extras:
        ex += f'''<path d="M84,150 C88,166 102,178 120,178 C138,178 152,166 156,150 C152,170 140,184 120,184 C100,184 88,170 84,150 Z" fill="url(#hairDeep)" opacity="0.92"/>
<path d="M104,148 C110,145 130,145 136,148 C130,147 110,147 104,148 Z" fill="url(#hairDeep)" opacity="0.85"/>
<path d="M92,158 C100,170 112,176 120,176" stroke="{L.hair[0]}" stroke-width="0.8" fill="none" opacity="0.4"/>'''
    if 'stubble' in L.extras:
        ex += f'<path d="M84,146 C90,168 104,180 120,180 C136,180 150,168 156,146 C150,174 136,186 120,186 C104,186 90,174 84,146 Z" fill="{L.hair[2]}" opacity="0.18"/>'
    return f'''<g id="faceBase" data-cache="1">
 <path d="{fp}" fill="url(#skin)"/>
 <path d="M156,96 C168,118 164,150 140,172 C154,152 158,128 156,96 Z" fill="{s3}" opacity="0.45" filter="url(#soft)"/>
 <path d="M100,172 C110,179 130,179 140,172 C132,184 108,184 100,172 Z" fill="{s3}" opacity="0.35" filter="url(#soft)"/>
 <ellipse cx="88" cy="128" rx="9" ry="5" fill="#FFFFFF" opacity="0.2" filter="url(#soft)"/>
 <ellipse cx="98" cy="117" rx="19" ry="15" fill="{s3}" opacity="0.18" filter="url(#soft)"/>
 <ellipse cx="142" cy="117" rx="19" ry="15" fill="{s3}" opacity="0.18" filter="url(#soft)"/>
 <path d="M121,123 C123.5,132 125.5,138 122.5,142 C120.5,143 117.5,142.6 116.5,141.6" stroke="{L.skin_line}" stroke-width="1.4" fill="none" stroke-linecap="round" opacity="0.7"/>
 <ellipse cx="118.6" cy="133" rx="1.5" ry="4" fill="#FFFFFF" opacity="0.35"/>
 {ex}
</g>
<ellipse id="blushL" cx="90" cy="136" rx="14" ry="8.5" fill="url(#blush)" opacity="0.6"/>
<ellipse id="blushR" cx="150" cy="136" rx="14" ry="8.5" fill="url(#blush)" opacity="0.6"/>'''

def eye(L, cx, side):
    s = -1 if side == 'R' else 1      # mirror for the right eye (outer corner on the right)
    cy = EYE_Y
    def X(dx): return cx + s * dx
    p = f'M{X(-15)},{cy+1} C{X(-12.5)},{cy-11} {X(11)},{cy-13} {X(15)},{cy-1} C{X(11)},{cy+9} {X(-11)},{cy+10} {X(-15)},{cy+1} Z'
    lash = L.lash
    flick = (f'<path d="M{X(-14.5)},{cy-5} L{X(-19)},{cy-8.5} M{X(-16)},{cy-1.5} L{X(-20.5)},{cy-3.5}" stroke="{lash}" stroke-width="1.8" stroke-linecap="round"/>'
             if L.lashes else '')
    lid_w = 3 if L.lashes else 2.4
    return f'''<g id="eye{side}" data-pivot="{cx},{cy}">
 <g id="eyeOpen{side}" data-pivot="{cx},{cy-2}">
  <path d="{p}" fill="url(#sclera)"/>
  <clipPath id="clip{side}"><path d="{p}"/></clipPath>
  <g clip-path="url(#clip{side})">
   <g id="iris{side}" data-pivot="{cx},{cy}">
    <circle cx="{cx}" cy="{cy+0.5}" r="10.2" fill="url(#iris)"/>
    <circle cx="{cx}" cy="{cy+0.5}" r="10.2" fill="none" stroke="{L.iris[3]}" stroke-width="1.2"/>
    <circle cx="{cx}" cy="{cy+1}" r="4.4" fill="#0A0619"/>
    <circle cx="{cx-3.6*s}" cy="{cy-3.8}" r="2.9" fill="#FFFFFF"/>
    <circle cx="{cx+3.8*s}" cy="{cy+4.2}" r="1.3" fill="#FFFFFF" opacity="0.85"/>
   </g>
   <path d="M{cx-16},{cy-14} L{cx+16},{cy-14} L{cx+16},{cy-4} C{cx+6},{cy-8} {cx-6},{cy-8} {cx-16},{cy-4} Z" fill="{L.iris[3]}" opacity="0.28"/>
  </g>
  <path d="M{X(-16.5)},{cy+1.5} C{X(-13.5)},{cy-13} {X(12)},{cy-15} {X(16.5)},{cy-2}" stroke="{lash}" stroke-width="{lid_w}" fill="none" stroke-linecap="round"/>
  {flick}
  <path d="M{X(-12)},{cy+8.5} C{X(-4)},{cy+11.5} {X(6)},{cy+11} {X(12)},{cy+7}" stroke="{L.skin_line}" stroke-width="0.9" fill="none" opacity="0.6"/>
 </g>
 <g id="eyeHappy{side}" display="none">
  <path d="M{cx-14},{cy+4} C{cx-8},{cy-8} {cx+8},{cy-8} {cx+14},{cy+4}" stroke="{lash}" stroke-width="3.4" fill="none" stroke-linecap="round"/>
  <path d="M{cx-11},{cy+8} C{cx-4},{cy+10} {cx+4},{cy+10} {cx+11},{cy+8}" stroke="{L.skin_line}" stroke-width="0.9" fill="none" opacity="0.5"/>
 </g>
 <g id="eyeClosed{side}" display="none">
  <path d="M{X(-15)},{cy+1} C{X(-8)},{cy+8} {X(8)},{cy+8} {X(15)},{cy+1}" stroke="{lash}" stroke-width="3" fill="none" stroke-linecap="round"/>
  {f'<path d="M{X(-14)},{cy+3} L{X(-18)},{cy+6}" stroke="{lash}" stroke-width="1.6" stroke-linecap="round"/>' if L.lashes else ''}
 </g>
</g>'''

def brows(L):
    c = L.brow
    shapes = {
        'soft': ('M82,99 C90,92 104,91 113,95.5 C104,95 93,96.5 84,102 Z', 'M158,99 C150,92 136,91 127,95.5 C136,95 147,96.5 156,102 Z'),
        'straight': ('M82,98 C92,95 104,94 113,95 C104,97 93,98 83,101 Z', 'M158,98 C148,95 136,94 127,95 C136,97 147,98 157,101 Z'),
        'arched': ('M82,101 C88,91 104,89 113,94.5 C104,93 92,94 84,103 Z', 'M158,101 C152,91 136,89 127,94.5 C136,93 148,94 156,103 Z'),
        'thick': ('M81,99 C90,91 104,90 114,95 C104,97 93,98 82,103 Z', 'M159,99 C150,91 136,90 126,95 C136,97 147,98 158,103 Z'),
    }
    l, r = shapes[L.brow_shape]
    return (f'<g id="browL" data-pivot="98,97"><path d="{l}" fill="{c}"/></g>'
            f'<g id="browR" data-pivot="142,97"><path d="{r}" fill="{c}"/></g>')

def mouth(L):
    x, y = MOUTH_X, MOUTH_Y
    l3 = L.lip[2]
    def lips_closed(w, curve, show='inline'):
        d = 'none' if show == 'none' else None
        return (f'<path d="M{x-w},{y-1} C{x-w*0.5},{y+curve} {x+w*0.5},{y+curve} {x+w},{y-1} C{x+w*0.55},{y+curve+4.5} {x-w*0.55},{y+curve+4.5} {x-w},{y-1} Z" fill="url(#lip)"/>'
                f'<path d="M{x-w-1},{y-1.4} C{x-w*0.5},{y+curve*0.9} {x+w*0.5},{y+curve*0.9} {x+w+1},{y-1.4}" stroke="{l3}" stroke-width="1.3" fill="none" stroke-linecap="round"/>'
                f'<ellipse cx="{x+1}" cy="{y+curve+2.2}" rx="{w*0.35}" ry="1" fill="#FFFFFF" opacity="0.3"/>')
    def open_mouth(w, h, top_curve=0.0, teeth=True, round_=False):
        if round_:
            d = f'M{x},{y-h*0.5} C{x+w},{y-h*0.5} {x+w},{y+h} {x},{y+h} C{x-w},{y+h} {x-w},{y-h*0.5} {x},{y-h*0.5} Z'
        else:
            d = (f'M{x-w},{y-1} C{x-w*0.5},{y-2+top_curve} {x+w*0.5},{y-2+top_curve} {x+w},{y-1} '
                 f'C{x+w*0.8},{y+h} {x-w*0.8},{y+h} {x-w},{y-1} Z')
        t = (f'<path d="M{x-w*0.7},{y-0.6} C{x-w*0.3},{y-1.6+top_curve} {x+w*0.3},{y-1.6+top_curve} {x+w*0.7},{y-0.6} L{x+w*0.62},{y+2.2} C{x+w*0.2},{y+1.4} {x-w*0.2},{y+1.4} {x-w*0.62},{y+2.2} Z" fill="#FFFFFF"/>'
             if teeth and not round_ and h > 5 else '')
        tongue = f'<ellipse cx="{x}" cy="{y+h*0.72}" rx="{w*0.5}" ry="{max(1.2, h*0.22)}" fill="url(#tongue)"/>' if h > 6 else ''
        return (f'<path d="{d}" fill="url(#mouthIn)"/>{t}{tongue}'
                f'<path d="{d}" fill="none" stroke="{l3}" stroke-width="1.4" stroke-linejoin="round"/>')
    parts = {
        'rest': lips_closed(12, 3.2),
        'smile': lips_closed(13, 5),
        'big': open_mouth(14, 9, top_curve=3, teeth=True),
        'sad': (f'<path d="M{x-10},{y+3} C{x-5},{y-2} {x+5},{y-2} {x+10},{y+3}" stroke="{l3}" stroke-width="1.6" fill="none" stroke-linecap="round"/>'
                f'<path d="M{x-8},{y+3} C{x-3},{y+1} {x+3},{y+1} {x+8},{y+3} C{x+3},{y+5} {x-3},{y+5} {x-8},{y+3} Z" fill="url(#lip)" opacity="0.8"/>'),
        'a': open_mouth(10.5, 12, teeth=True),
        'e': open_mouth(14, 6, top_curve=1, teeth=True),
        'o': open_mouth(7, 9, round_=True),
        'm': (f'<path d="M{x-11},{y} C{x-5},{y+1.5} {x+5},{y+1.5} {x+11},{y}" stroke="{l3}" stroke-width="2" fill="none" stroke-linecap="round"/>'
              f'<path d="M{x-9},{y+0.5} C{x-4},{y+4} {x+4},{y+4} {x+9},{y+0.5} Z" fill="url(#lip)"/>'),
        'f': (open_mouth(11, 4, teeth=True) +
              f'<path d="M{x-10},{y+2.5} C{x-4},{y+6} {x+4},{y+6} {x+10},{y+2.5}" stroke="url(#lip)" stroke-width="2.6" fill="none" stroke-linecap="round"/>'),
        'laugh': open_mouth(15, 13, top_curve=3.5, teeth=True),
        'yawn': open_mouth(9, 16, round_=True),
    }
    out = f'<g id="mouth" data-pivot="{x},{y}">'
    for v in VISEMES:
        disp = '' if v == 'rest' else ' display="none"'
        out += f'<g id="mouth_{v}" data-pivot="{x},{y}"{disp}>{parts[v]}</g>'
    return out + '</g>'

# ---------------- hair ----------------

def hair_back(L):
    st = L.hair_style
    if st == 'bob':
        d = 'M62,120 C56,66 86,38 122,38 C160,38 188,66 182,122 C186,152 182,184 168,206 C160,196 150,188 140,186 L102,186 C92,188 80,196 72,206 C58,184 56,152 62,120 Z'
    elif st == 'long':
        d = 'M60,118 C54,64 86,36 122,36 C160,36 190,64 182,120 C190,170 192,230 184,262 C170,250 156,236 150,214 L92,214 C84,236 70,250 56,262 C48,230 52,170 60,118 Z'
    elif st == 'bun':
        d = 'M64,116 C60,68 88,42 122,42 C158,42 184,68 178,116 C180,140 174,160 164,172 C150,182 92,182 78,172 C66,160 62,140 64,116 Z'
    elif st == 'spiky':
        d = 'M66,112 C62,70 88,46 120,46 C154,46 178,70 174,112 C174,130 170,146 164,156 L76,156 C70,146 66,130 66,112 Z'
    else:  # short / crop / wavy
        d = 'M66,112 C62,68 90,44 121,44 C154,44 180,68 174,112 C175,132 171,148 165,158 L75,158 C69,148 65,132 66,112 Z'
    extra = ''
    if st == 'bun':
        extra = ('<circle cx="120" cy="36" r="20" fill="url(#hair)"/>'
                 '<path d="M106,30 C112,22 128,22 134,30" stroke="url(#shine)" stroke-width="3" fill="none" stroke-linecap="round"/>'
                 '<path d="M102,46 C110,52 130,52 138,46" stroke="{0}" stroke-width="3" fill="none"/>'.format(L.accent[0]))
    return f'<g id="hairBack" data-pivot="120,190" data-cache="1">{extra}<path d="{d}" fill="url(#hairDeep)"/></g>'

def hair_front(L):
    st = L.hair_style
    h1, h2, h3 = L.hair
    locks = ''
    if st in ('bob', 'long'):
        ly = 196 if st == 'bob' else 236
        locks = (f'<g id="lockL" data-pivot="74,104" data-cache="1"><path d="M70,104 C62,130 62,170 76,{ly} C80,{ly-22} 80,152 84,132 C84,120 80,110 70,104 Z" fill="url(#hairLock)"/>'
                 f'<path d="M74,150 C74,164 76,176 79,{ly-10}" stroke="{L.hair_shine}" stroke-width="1.2" fill="none" opacity="0.45"/></g>'
                 f'<g id="lockR" data-pivot="166,104" data-cache="1"><path d="M170,104 C178,130 178,170 164,{ly} C160,{ly-22} 160,152 156,132 C156,120 160,110 170,104 Z" fill="url(#hairDeep)"/>'
                 f'<path d="M166,150 C166,164 164,176 161,{ly-10}" stroke="{h1}" stroke-width="1" fill="none" opacity="0.4"/></g>')
        fringe = (f'<path d="M68,114 C62,70 92,44 124,44 C158,44 178,70 172,114 C170,106 166,100 160,97 C160,103 158,107 154,110 '
                  f'C148,96 138,88 128,86 C120,90 110,92 98,92 C88,93 78,100 68,114 Z" fill="url(#hair)"/>'
                  f'<path d="M90,62 C104,72 118,82 128,86 C116,89 104,90 96,91 C86,94 76,100 70,110 C72,90 80,74 90,62 Z" fill="{h1}" opacity="0.45"/>'
                  f'<path d="M128,86 C138,88 146,94 150,104 C152,96 150,88 146,82 C140,76 130,70 118,66" fill="{h3}" opacity="0.45"/>'
                  f'<path d="M96,91 C106,82 116,72 122,62" stroke="{h3}" stroke-width="1.1" fill="none" opacity="0.55"/>'
                  f'<path d="M150,104 C150,92 146,82 138,74" stroke="{h3}" stroke-width="1.1" fill="none" opacity="0.5"/>'
                  f'<path d="M84,64 C100,52 128,48 152,58" stroke="url(#shine)" stroke-width="6" fill="none" stroke-linecap="round"/>'
                  f'<path d="M80,98 C88,90 100,84 112,80" stroke="{L.hair_shine}" stroke-width="1.3" fill="none" opacity="0.5"/>')
    elif st == 'bun':
        locks = (f'<g id="lockL" data-pivot="76,100" data-cache="1"><path d="M74,100 C68,120 70,146 78,160 C78,144 80,128 84,114 Z" fill="url(#hairLock)"/></g>'
                 f'<g id="lockR" data-pivot="164,100" data-cache="1"><path d="M166,100 C172,120 170,146 162,160 C162,144 160,128 156,114 Z" fill="url(#hairDeep)"/></g>')
        fringe = (f'<path d="M70,110 C66,70 92,48 122,48 C154,48 176,70 170,108 C162,90 148,78 128,74 C110,74 94,80 84,92 C78,98 74,104 70,110 Z" fill="url(#hair)"/>'
                  f'<path d="M84,92 C96,78 114,72 132,74" stroke="{h3}" stroke-width="1.1" fill="none" opacity="0.5"/>'
                  f'<path d="M88,62 C104,52 130,50 150,60" stroke="url(#shine)" stroke-width="5" fill="none" stroke-linecap="round"/>')
    elif st == 'spiky':
        fringe = (f'<path d="M68,112 C60,80 72,54 96,46 L94,34 L110,44 L114,28 L126,42 L136,30 L140,46 L156,38 L154,54 C170,64 176,86 172,110 '
                  f'C166,98 160,90 152,86 L150,98 L140,88 L132,100 L124,86 L114,98 L106,86 L96,98 L90,88 C80,94 72,102 68,112 Z" fill="url(#hair)"/>'
                  f'<path d="M100,52 C112,44 130,42 146,48" stroke="url(#shine)" stroke-width="4" fill="none" stroke-linecap="round"/>'
                  f'<path d="M110,44 L106,64 M126,42 L124,62 M140,46 L136,64" stroke="{h3}" stroke-width="1" opacity="0.5"/>')
    elif st == 'longsilver':
        fringe = ''
    elif st == 'wavy':
        fringe = (f'<path d="M68,112 C62,72 90,46 122,46 C154,46 178,70 172,110 C166,96 156,86 144,82 C146,92 140,98 134,100 '
                  f'C132,90 124,82 114,82 C110,92 100,98 90,96 C92,90 92,86 90,82 C80,90 72,100 68,112 Z" fill="url(#hair)"/>'
                  f'<path d="M90,82 C98,74 108,70 118,70 M114,82 C120,74 130,72 140,74" stroke="{h3}" stroke-width="1.2" fill="none" opacity="0.5"/>'
                  f'<path d="M86,62 C100,52 128,48 150,58" stroke="url(#shine)" stroke-width="5" fill="none" stroke-linecap="round"/>')
    else:  # crop
        fringe = (f'<path d="M68,110 C64,72 90,48 121,48 C154,48 178,72 172,108 C168,98 162,92 154,88 C140,82 120,80 104,84 C90,88 76,98 68,110 Z" fill="url(#hair)"/>'
                  f'<path d="M80,96 C94,86 112,82 130,82 C142,82 152,84 160,88" stroke="{h3}" stroke-width="1.2" fill="none" opacity="0.5"/>'
                  f'<path d="M88,62 C104,54 128,52 148,58" stroke="url(#shine)" stroke-width="4.5" fill="none" stroke-linecap="round"/>')
    return f'{locks}<g id="fringe" data-pivot="120,60" data-cache="1">{fringe}</g>'

# ---------------- accessories ----------------

def headphones(L):
    a1 = L.accent[0]
    st = L.accessory
    if st == 'none':
        return ''
    if st == 'earpiece':
        return (f'<g id="phones" data-cache="1"><path d="M166,104 C176,104 178,124 168,128" stroke="#2A2F48" stroke-width="7" fill="none" stroke-linecap="round"/>'
                f'<path d="M166,104 C176,104 178,124 168,128" stroke="url(#metal)" stroke-width="3.4" fill="none" stroke-linecap="round"/></g>'
                f'<g id="ledR"><circle cx="172" cy="116" r="2.4" fill="{a1}"/><circle cx="172" cy="116" r="7" fill="url(#glow)" opacity="0.6"/></g>'
                f'<g id="ledL"></g>')
    band = (f'<path d="M66,112 C60,48 180,48 174,112" stroke="#0B0D1A" stroke-width="10" fill="none" stroke-linecap="round"/>'
            f'<path d="M66,112 C60,48 180,48 174,112" stroke="url(#metal)" stroke-width="6" fill="none" stroke-linecap="round"/>'
            f'<path d="M78,70 C92,58 108,54 120,54" stroke="#FFFFFF" stroke-width="1.4" fill="none" opacity="0.8" stroke-linecap="round"/>')
    cups = ''
    for x in (53, 165):
        cups += (f'<rect x="{x}" y="103" width="22" height="42" rx="11" fill="url(#cup)"/>'
                 f'<rect x="{x}" y="103" width="22" height="42" rx="11" fill="none" stroke="url(#metal)" stroke-width="1.8"/>')
    mic = ''
    if st == 'studio':
        mic = (f'<path d="M175,140 C172,156 160,164 144,166" stroke="#0B0D1A" stroke-width="3.6" fill="none" stroke-linecap="round"/>'
               f'<path d="M175,140 C172,156 160,164 144,166" stroke="url(#metal)" stroke-width="1.7" fill="none" stroke-linecap="round"/>'
               f'<circle cx="143" cy="166" r="3.3" fill="#0B0D1A"/>')
    leds = ''
    for side, x in (('L', 64), ('R', 176)):
        leds += (f'<g id="led{side}"><ellipse cx="{x}" cy="124" rx="11" ry="17" fill="url(#glow)" opacity="0.5"/>'
                 f'<rect x="{x-3.5}" y="112" width="7" height="24" rx="3.5" fill="none" stroke="{a1}" stroke-width="1.7"/>'
                 + (f'<circle cx="143" cy="166" r="1.4" fill="{a1}"/>' if side == 'R' and st == 'studio' else '') + '</g>')
    return f'<g id="phones" data-cache="1">{band}{cups}{mic}</g>{leds}'

def glasses(L):
    if 'glasses' not in L.extras:
        return ''
    m = L.metal[3]
    return (f'<g id="glasses" data-cache="1">'
            f'<rect x="82" y="104" width="32" height="25" rx="9" fill="#FFFFFF" fill-opacity="0.08" stroke="{m}" stroke-width="2.2"/>'
            f'<rect x="126" y="104" width="32" height="25" rx="9" fill="#FFFFFF" fill-opacity="0.08" stroke="{m}" stroke-width="2.2"/>'
            f'<path d="M114,112 C117,109 123,109 126,112" stroke="{m}" stroke-width="2" fill="none"/>'
            f'<path d="M86,108 L96,106" stroke="#FFFFFF" stroke-width="1.6" opacity="0.6" stroke-linecap="round"/>'
            f'<path d="M130,108 L140,106" stroke="#FFFFFF" stroke-width="1.6" opacity="0.6" stroke-linecap="round"/></g>')

# ---------------- body and arms ----------------

def body(L):
    a1, a2 = L.accent
    of = L.outfit
    torso = 'M50,330 C50,262 56,232 72,216 C80,210 92,208 100,208 L140,208 C148,208 160,210 168,216 C184,232 190,262 190,330 Z'
    lit = 'M50,330 C50,258 58,228 84,212 L92,212 C74,228 66,262 66,330 Z'
    detail = ''
    collar = ''
    if of == 'techjacket':
        detail = (f'<path d="M120,222 L120,300" stroke="url(#trim)" stroke-width="2" opacity="0.9"/>'
                  f'<path d="M120,222 L120,300" stroke="{a1}" stroke-width="7" opacity="0.16" filter="url(#soft)"/>'
                  f'<path d="M92,236 C98,254 100,276 98,300 M148,236 C142,254 140,276 142,300" stroke="#0A0B18" stroke-opacity="0.5" stroke-width="1.4" fill="none"/>'
                  f'<g><circle cx="120" cy="262" r="7" fill="#0E1024" stroke="url(#trim)" stroke-width="1.6"/><path d="M117,261 L120,258 L123,261 L120,266 Z" fill="{a1}"/></g>')
        collar = (f'<path d="M90,190 C100,210 140,210 150,190 L160,206 C148,226 92,226 80,206 Z" fill="{L.cloth[0]}"/>'
                  f'<path d="M90,190 C100,210 140,210 150,190" stroke="url(#trim)" stroke-width="1.5" fill="none"/>'
                  f'<path d="M80,206 C92,226 148,226 160,206" stroke="#0A0B18" stroke-opacity="0.5" stroke-width="1.2" fill="none"/>')
    elif of == 'cardigan':   # Ayaan: shirt + knit cardigan
        detail = (f'<path d="M104,212 L120,252 L136,212 Z" fill="#F2F3F8"/>'
                  f'<path d="M110,212 L120,236 L130,212" stroke="#9AA0B8" stroke-width="1" fill="none"/>'
                  f'<path d="M84,212 C96,240 108,270 110,300 L48,300 C48,258 58,228 84,212 Z" fill="#000000" opacity="0.12"/>'
                  f'<path d="M156,212 C144,240 132,270 130,300 L192,300 C192,258 182,228 156,212 Z" fill="#000000" opacity="0.22"/>'
                  f'<path d="M110,300 C108,270 96,240 84,212 M130,300 C132,270 144,240 156,212" stroke="{a1}" stroke-width="1.6" fill="none" opacity="0.8"/>'
                  f'<circle cx="112" cy="268" r="1.8" fill="{a2}"/><circle cx="111" cy="284" r="1.8" fill="{a2}"/>')
        collar = (f'<path d="M98,198 L104,214 L120,226 L136,214 L142,198 L134,204 L120,214 L106,204 Z" fill="#FFFFFF"/>'
                  f'<path d="M106,204 L120,214 L134,204" stroke="#AEB3C8" stroke-width="1" fill="none"/>')
    elif of == 'hoodie':     # Kai: sporty hoodie
        detail = (f'<path d="M96,214 C100,236 102,256 100,268 M144,214 C140,236 138,256 140,268" stroke="#FFFFFF" stroke-width="2.2" fill="none" stroke-linecap="round" opacity="0.85"/>'
                  f'<path d="M78,262 C100,256 140,256 162,262 L160,292 C136,284 104,284 80,292 Z" fill="#000000" opacity="0.18"/>'
                  f'<path d="M80,236 L160,236" stroke="{a1}" stroke-width="3" opacity="0.8"/>')
        collar = (f'<path d="M78,206 C86,188 154,188 162,206 C150,222 90,222 78,206 Z" fill="{L.cloth[1]}"/>'
                  f'<path d="M84,206 C96,218 144,218 156,206" stroke="#000000" stroke-opacity="0.3" stroke-width="1.4" fill="none"/>')
    elif of == 'blouse':     # Zara: wrap top with neckline
        detail = (f'<path d="M100,212 C108,230 116,244 120,250 C124,244 132,230 140,212 Z" fill="url(#skin)"/>'
                  f'<path d="M100,212 C108,230 116,244 120,250 L126,300 M140,212 C132,230 124,244 120,250" stroke="{L.cloth[2]}" stroke-width="1.4" fill="none" opacity="0.7"/>'
                  f'<path d="M86,214 C92,244 96,270 94,300" stroke="#FFFFFF" stroke-opacity="0.15" stroke-width="2" fill="none"/>'
                  f'<circle cx="120" cy="226" r="3.4" fill="{a1}"/><circle cx="120" cy="226" r="6" fill="url(#glow)" opacity="0.5"/>')
        collar = ''
    elif of == 'coat':       # Sage: long coat with lapels
        detail = (f'<path d="M100,212 L120,262 L140,212 Z" fill="{L.cloth[2]}"/>'
                  f'<path d="M84,212 L108,250 L100,300 M156,212 L132,250 L140,300" stroke="{L.cloth[0]}" stroke-width="5" fill="none" stroke-linejoin="round"/>'
                  f'<path d="M84,212 L108,250 M156,212 L132,250" stroke="{a1}" stroke-width="1.2" fill="none" opacity="0.8"/>'
                  f'<circle cx="114" cy="278" r="2.2" fill="url(#metal)"/>')
        collar = f'<path d="M100,196 C108,214 132,214 140,196 L144,210 C134,226 106,226 96,210 Z" fill="{L.cloth[0]}"/>'
    elif of == 'kurta':      # Rehan: band collar kurta + waistcoat
        detail = (f'<path d="M84,212 C94,236 100,266 100,300 L48,300 C48,258 58,228 84,212 Z" fill="{L.cloth[2]}" opacity="0.85"/>'
                  f'<path d="M156,212 C146,236 140,266 140,300 L192,300 C192,258 182,228 156,212 Z" fill="{L.cloth[2]}" opacity="0.85"/>'
                  f'<path d="M100,300 C100,266 94,236 84,212 M140,300 C140,266 146,236 156,212" stroke="{a1}" stroke-width="1.4" fill="none" opacity="0.9"/>'
                  f'<path d="M120,214 L120,262" stroke="#C7B8A0" stroke-width="1"/>'
                  f'<circle cx="120" cy="226" r="1.6" fill="url(#metal)"/><circle cx="120" cy="240" r="1.6" fill="url(#metal)"/><circle cx="120" cy="254" r="1.6" fill="url(#metal)"/>')
        collar = (f'<path d="M98,196 C104,206 136,206 142,196 L144,208 C136,218 104,218 96,208 Z" fill="#F3EBDD"/>'
                  f'<path d="M96,208 C104,218 136,218 144,208" stroke="#C7B8A0" stroke-width="1" fill="none"/>')
    return (f'<g id="body" data-cache="1"><path d="{torso}" fill="url(#cloth)"/><path d="{lit}" fill="#FFFFFF" opacity="0.08"/>'
            f'<path d="M62,240 C66,228 76,220 88,215" stroke="#FFFFFF" stroke-opacity="0.18" stroke-width="2" fill="none" stroke-linecap="round"/>'
            f'{detail}</g>'
            f'<g id="neck" data-cache="1"><path d="M107,168 L107,198 C113,205 127,205 133,198 L133,168 Z" fill="url(#neck)"/>'
            f'<ellipse cx="120" cy="176" rx="18" ry="6" fill="{L.skin[2]}" opacity="0.5" filter="url(#soft)"/></g>'
            f'<g id="collar" data-cache="1">{collar}</g>')

def hand(L, side, shape, x):
    inner = 1 if side == 'L' else -1      # direction toward the body centre
    s1, s2, s3 = L.skin
    y = HAND_Y
    line = L.skin_line
    palm = f'<ellipse cx="{x}" cy="{y+6}" rx="8" ry="8.6" fill="url(#skinArm)"/>'
    if shape == 'relaxed':
        g = (palm + f'<path d="M{x-6},{y+11} C{x-4},{y+17} {x+4},{y+17} {x+6},{y+11}" fill="url(#skinArm)"/>'
             f'<path d="M{x-3},{y+12} L{x-3},{y+15} M{x+0.5},{y+12.5} L{x+0.5},{y+16} M{x+4},{y+12} L{x+4},{y+14.6}" stroke="{line}" stroke-width="0.8" opacity="0.7" stroke-linecap="round"/>'
             f'<path d="M{x+inner*6},{y+2} C{x+inner*11},{y+6} {x+inner*10},{y+12} {x+inner*6},{y+13}" fill="url(#skinArm)" stroke="{line}" stroke-width="0.7" stroke-opacity="0.6"/>')
    elif shape == 'open':
        fingers = ''
        for i, (dx, ln, ang) in enumerate([(-5.5, 11, -14), (-1.8, 13, -4), (1.9, 12.5, 5), (5.4, 10, 14)]):
            fingers += f'<rect x="{x+dx-1.9}" y="{y+10}" width="3.8" height="{ln}" rx="1.9" fill="url(#skinArm)" stroke="{line}" stroke-width="0.6" stroke-opacity="0.6" transform="rotate({ang} {x+dx} {y+11})"/>'
        g = (fingers + palm +
             f'<rect x="{x+inner*7-2}" y="{y+1}" width="4" height="10" rx="2" fill="url(#skinArm)" stroke="{line}" stroke-width="0.6" stroke-opacity="0.6" transform="rotate({-inner*38} {x+inner*7} {y+3})"/>')
    elif shape == 'thumb':
        g = (f'<rect x="{x-7.5}" y="{y+1}" width="15" height="13" rx="6" fill="url(#skinArm)"/>'
             f'<path d="M{x-5},{y+5} L{x+5},{y+5} M{x-5},{y+8.6} L{x+5},{y+8.6}" stroke="{line}" stroke-width="0.8" opacity="0.6" stroke-linecap="round"/>'
             f'<rect x="{x+inner*4-2.4}" y="{y+10}" width="4.8" height="12" rx="2.4" fill="url(#skinArm)" stroke="{line}" stroke-width="0.7" stroke-opacity="0.7"/>')
    elif shape == 'point':
        g = (f'<rect x="{x-7.5}" y="{y+1}" width="15" height="13" rx="6" fill="url(#skinArm)"/>'
             f'<rect x="{x-inner*3-1.9}" y="{y+10}" width="3.8" height="14" rx="1.9" fill="url(#skinArm)" stroke="{line}" stroke-width="0.6" stroke-opacity="0.6"/>'
             f'<path d="M{x+inner*6},{y+4} C{x+inner*9},{y+7} {x+inner*8},{y+11} {x+inner*4},{y+12}" fill="url(#skinArm)" stroke="{line}" stroke-width="0.6" stroke-opacity="0.6"/>')
    else:  # fist
        g = (f'<rect x="{x-7.5}" y="{y+1}" width="15" height="14" rx="6.5" fill="url(#skinArm)"/>'
             f'<path d="M{x-5},{y+5.5} L{x+5},{y+5.5} M{x-5},{y+9.5} L{x+5},{y+9.5}" stroke="{line}" stroke-width="0.8" opacity="0.6" stroke-linecap="round"/>')
    disp = '' if shape == 'relaxed' else ' display="none"'
    return f'<g id="hand{side}_{shape}"{disp}>{g}</g>'

def arm(L, side):
    x = SH_L if side == 'L' else SH_R
    a1 = L.accent[0]
    out = -1 if side == 'L' else 1
    c1, c2, c3 = L.cloth
    # shoulder cap (round, so rotation never shows a seam), tapered upper sleeve with a fold, elbow joint
    upper = (f'<circle cx="{x}" cy="{SH_Y}" r="12.5" fill="url(#sleeve)"/>'
             f'<path d="M{x-12},{SH_Y} L{x-9},{EL_Y} L{x+9},{EL_Y} L{x+12},{SH_Y} Z" fill="url(#sleeve)"/>'
             f'<path d="M{x+out*9},{SH_Y-4} C{x+out*11},{SH_Y+12} {x+out*10},{EL_Y-12} {x+out*8},{EL_Y-2}" stroke="#FFFFFF" stroke-width="1.6" stroke-opacity="0.18" fill="none" stroke-linecap="round"/>'
             f'<path d="M{x-out*8},{SH_Y+14} C{x-out*4},{SH_Y+18} {x+out*2},{SH_Y+18} {x+out*6},{SH_Y+15}" stroke="{c3}" stroke-width="1.2" stroke-opacity="0.6" fill="none"/>')
    fore = (f'<circle cx="{x}" cy="{EL_Y}" r="9" fill="url(#sleeve)"/>'
            f'<path d="M{x-9},{EL_Y} L{x-7.5},{HAND_Y-2} L{x+7.5},{HAND_Y-2} L{x+9},{EL_Y} Z" fill="url(#sleeve)"/>'
            f'<path d="M{x-out*6},{EL_Y+6} C{x-out*2},{EL_Y+9} {x+out*3},{EL_Y+9} {x+out*6},{EL_Y+6}" stroke="{c3}" stroke-width="1.1" stroke-opacity="0.6" fill="none"/>'
            f'<path d="M{x-8},{HAND_Y-7} L{x+8},{HAND_Y-7} L{x+7.6},{HAND_Y} L{x-7.6},{HAND_Y} Z" fill="{c3}"/>'
            f'<path d="M{x-8},{HAND_Y-7} L{x+8},{HAND_Y-7}" stroke="{a1}" stroke-width="1.4" opacity="0.9"/>')
    hands = ''.join(hand(L, side, h, x) for h in HANDS)
    return (f'<g id="arm{side}" data-pivot="{x},{SH_Y}">{upper}'
            f'<g id="fore{side}" data-pivot="{x},{EL_Y}">{hands}{fore}</g></g>')

def character(L, preview_bg=True):
    bg = ('<rect data-preview="1" width="240" height="300" fill="#262E4A"/>' if preview_bg else '')
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 240 300" width="720" height="900"><defs>{defs(L)}</defs>
{bg}
{hair_back(L)}
{body(L)}
<g id="head" data-pivot="120,190">
{face_base(L)}
{eye(L, EYE_L, 'L')}
{eye(L, EYE_R, 'R')}
{mouth(L)}
{hair_front(L)}
{brows(L)}
{glasses(L)}
{headphones(L)}
</g>
{arm(L, 'L')}
{arm(L, 'R')}
</svg>'''
