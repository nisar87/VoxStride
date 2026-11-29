"""Premium illustrated mode: the same rig and layer ids as the Classic art (CharacterRig/CompanionMotion drive both),
drawn with an advanced-vector look: adult proportions, painted cel shading, rim light, layered irises with catchlights,
individual lashes, glossy lips, many-lock layered hair with shine bands, pearl/metal materials and a pendant.
Everything is generated here; nothing is traced or copied from the reference images."""
import math, random
import art
from art import Look, EYE_L, EYE_R, EYE_Y, MOUTH_X, MOUTH_Y, SH_L, SH_R, SH_Y, EL_Y, HAND_Y

RIM = '#C8B6FF'

def defs(L):
    s1, s2, s3 = L.skin
    c1, c2, c3 = L.cloth
    return art.defs(L) + f'''
<radialGradient id="pSkin" cx="0.44" cy="0.34" r="0.78" fx="0.38" fy="0.26"><stop offset="0" stop-color="{s1}"/><stop offset="0.5" stop-color="{s2}"/><stop offset="0.86" stop-color="{s3}"/><stop offset="1" stop-color="{s3}"/></radialGradient>
<linearGradient id="pRim" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="{RIM}" stop-opacity="0"/><stop offset="1" stop-color="{RIM}" stop-opacity="0.75"/></linearGradient>
<linearGradient id="pPearl" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#FFFFFF"/><stop offset="0.25" stop-color="{c1}"/><stop offset="0.55" stop-color="{c2}"/><stop offset="0.8" stop-color="{c1}"/><stop offset="1" stop-color="{c3}"/></linearGradient>
<linearGradient id="pPearlV" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#FFFFFF"/><stop offset="0.4" stop-color="{c1}"/><stop offset="1" stop-color="{c2}"/></linearGradient>
<linearGradient id="pSleeve" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="{c2}"/><stop offset="0.35" stop-color="#FFFFFF"/><stop offset="0.6" stop-color="{c1}"/><stop offset="1" stop-color="{c3}"/></linearGradient>
<linearGradient id="pInner" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="{L.accent[1]}"/><stop offset="1" stop-color="#2A1868"/></linearGradient>
<radialGradient id="pIris" cx="0.5" cy="0.6" r="0.6"><stop offset="0" stop-color="{L.iris[0]}"/><stop offset="0.35" stop-color="{L.iris[1]}"/><stop offset="0.75" stop-color="{L.iris[2]}"/><stop offset="1" stop-color="{L.iris[3]}"/></radialGradient>
<linearGradient id="pLipU" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="{L.lip[1]}"/><stop offset="1" stop-color="{L.lip[0]}"/></linearGradient>
<linearGradient id="pLipL" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="{L.lip[0]}"/><stop offset="0.6" stop-color="{L.lip[1]}"/><stop offset="1" stop-color="{L.lip[2]}"/></linearGradient>
<linearGradient id="pShadow" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="{s3}" stop-opacity="0.7"/><stop offset="1" stop-color="{s3}" stop-opacity="0"/></linearGradient>
<linearGradient id="pGem" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#F4E8FF"/><stop offset="0.45" stop-color="{L.accent[1]}"/><stop offset="1" stop-color="#3A1B8C"/></linearGradient>
<filter id="pBlur3" x="-40%" y="-40%" width="180%" height="180%"><feGaussianBlur stdDeviation="3"/></filter>
<filter id="pBlur1" x="-40%" y="-40%" width="180%" height="180%"><feGaussianBlur stdDeviation="1.1"/></filter>
'''

FACE = 'M76,104 C75,70 95,50 120,50 C145,50 165,70 164,104 C164,124 160,142 151,156 C143,168 132,176 120,177 C108,176 97,168 89,156 C80,142 76,124 76,104 Z'

def _extras(L):
    ex = ''
    if 'freckles' in L.extras:
        for x, y in [(88, 131), (93, 135), (97, 130), (84, 135), (152, 131), (147, 135), (143, 130), (156, 135), (91, 139), (149, 139)]:
            ex += f'<circle cx="{x}" cy="{y}" r="0.85" fill="#A8604E" opacity="0.5"/>'
    if 'beard' in L.extras:
        ex += (f'<path d="M86,148 C90,164 104,176 120,176 C136,176 150,164 154,148 C150,170 138,184 120,184 C102,184 90,170 86,148 Z" fill="url(#hairDeep)" opacity="0.9"/>'
               f'<path d="M106,147 C112,144.5 128,144.5 134,147 C128,146.2 112,146.2 106,147 Z" fill="url(#hairDeep)" opacity="0.85"/>')
    if 'stubble' in L.extras:
        ex += f'<path d="M86,144 C92,166 104,178 120,178 C136,178 148,166 154,144 C148,172 136,184 120,184 C104,184 92,172 86,144 Z" fill="{L.hair[2]}" opacity="0.16"/>'
    return ex

def face_base(L):
    s1, s2, s3 = L.skin
    return f'''<g id="faceBase" data-cache="1">
 <path d="{FACE}" fill="url(#pSkin)"/>
 <path d="M150,82 C162,100 162,128 152,152 C144,166 134,174 122,177 C138,166 150,146 154,122 C156,108 154,94 150,82 Z" fill="{s3}" opacity="0.42" filter="url(#pBlur1)"/>
 <path d="M89,156 C98,170 110,177 120,177 C130,177 142,170 151,156 C144,172 132,182 120,182 C108,182 96,172 89,156 Z" fill="{s3}" opacity="0.3"/>
 <path d="M160,92 C165,112 163,132 154,150" stroke="url(#pRim)" stroke-width="2.2" fill="none" stroke-linecap="round" opacity="0.85"/>
 <ellipse cx="96" cy="134" rx="11" ry="6" fill="#FFFFFF" opacity="0.16" filter="url(#pBlur3)"/>
 <path d="M118.5,108 C118,118 117.4,128 116.8,135" stroke="#FFFFFF" stroke-width="1.6" opacity="0.22" stroke-linecap="round"/>
 <path d="M123.5,110 C124,120 124.6,129 125.4,136" stroke="{s3}" stroke-width="1.4" opacity="0.3" stroke-linecap="round"/>
 <path d="M114,141 C116,143.5 119,144.2 121.5,143.6 C123.5,143.2 125,142 126,140.5" stroke="{L.skin_line}" stroke-width="1.1" fill="none" stroke-linecap="round" opacity="0.75"/>
 <path d="M115.5,139.6 C116.6,141.2 118.2,141.4 119,140.6 M124.5,139.6 C123.4,141.2 121.8,141.4 121,140.6" stroke="{L.skin_line}" stroke-width="0.9" fill="none" opacity="0.6"/>
 <ellipse cx="120.5" cy="135.5" rx="2.4" ry="1.4" fill="#FFFFFF" opacity="0.35"/>
 <path d="M104,163 C112,166 128,166 136,163" stroke="{s3}" stroke-width="1" fill="none" opacity="0.35"/>
 {_extras(L)}
</g>
<ellipse id="blushL" cx="92" cy="134" rx="13" ry="7" fill="url(#blush)" opacity="0.55"/>
<ellipse id="blushR" cx="148" cy="134" rx="13" ry="7" fill="url(#blush)" opacity="0.55"/>'''

def eye(L, cx, side):
    s = -1 if side == 'R' else 1
    cy = EYE_Y
    X = lambda dx: cx + s * dx
    # almond shape, outer corner slightly lifted
    p = f'M{X(-13)},{cy+1.5} C{X(-9)},{cy-8.5} {X(8)},{cy-10} {X(14)},{cy-2.5} C{X(9)},{cy+6.5} {X(-8)},{cy+7.5} {X(-13)},{cy+1.5} Z'
    rays = ''.join(f'<path d="M{cx + 3.2*math.cos(a)},{cy+0.6 + 3.2*math.sin(a)} L{cx + 8.2*math.cos(a)},{cy+0.6 + 8.2*math.sin(a)}" stroke="{L.iris[0]}" stroke-width="0.5" opacity="0.45"/>' for a in [i * math.pi / 9 for i in range(18)])
    lashes = ''.join(f'<path d="M{X(dx)},{cy+dy} q{s*(2+k*0.25)},{-3.2-k*0.2} {s*(3.4+k*0.35)},{-4.6-k*0.25}" stroke="{L.lash}" stroke-width="0.9" fill="none" stroke-linecap="round"/>' for k, (dx, dy) in enumerate([(8, -7.4), (11.2, -5.4), (13.4, -3.4)]))
    return f'''<g id="eye{side}" data-pivot="{cx},{cy}">
 <ellipse cx="{cx}" cy="{cy-7}" rx="17" ry="8" fill="{L.accent[1]}" opacity="0.16" filter="url(#pBlur3)"/>
 <g id="eyeOpen{side}" data-pivot="{cx},{cy-2}">
  <path d="{p}" fill="url(#sclera)"/>
  <clipPath id="clip{side}"><path d="{p}"/></clipPath>
  <g clip-path="url(#clip{side})">
   <g id="iris{side}" data-pivot="{cx},{cy}">
    <circle cx="{cx}" cy="{cy+0.6}" r="8.6" fill="url(#pIris)"/>
    {rays}
    <circle cx="{cx}" cy="{cy+0.6}" r="8.6" fill="none" stroke="{L.iris[3]}" stroke-width="1.1"/>
    <circle cx="{cx}" cy="{cy+1}" r="3.4" fill="#0A0619"/>
    <ellipse cx="{cx-2.8*s}" cy="{cy-2.6}" rx="2.4" ry="2" fill="#FFFFFF"/>
    <circle cx="{cx+3.4*s}" cy="{cy+3.8}" r="1" fill="#FFFFFF" opacity="0.8"/>
    <path d="M{cx-6},{cy+5} C{cx-2},{cy+7.5} {cx+2},{cy+7.5} {cx+6},{cy+5}" stroke="{L.iris[0]}" stroke-width="1.2" fill="none" opacity="0.5"/>
   </g>
   <path d="M{cx-16},{cy-13} L{cx+16},{cy-13} L{cx+16},{cy-3} C{cx+6},{cy-7} {cx-6},{cy-7} {cx-16},{cy-3} Z" fill="{L.iris[3]}" opacity="0.32"/>
  </g>
  <path d="M{X(-13.5)},{cy+1.8} C{X(-9)},{cy-9.5} {X(8)},{cy-11} {X(14.5)},{cy-2.6}" stroke="{L.lash}" stroke-width="2.6" fill="none" stroke-linecap="round"/>
  {f'<path d="M{X(14.5)},{cy-2.6} L{X(19)},{cy-6}" stroke="{L.lash}" stroke-width="1.8" stroke-linecap="round"/>' + lashes if L.lashes else ''}
  <path d="M{X(-11)},{cy-12.5} C{X(-4)},{cy-16} {X(6)},{cy-16} {X(12)},{cy-11}" stroke="{L.skin_line}" stroke-width="0.9" fill="none" opacity="0.55"/>
  <path d="M{X(-10)},{cy+5.6} C{X(-3)},{cy+8.4} {X(5)},{cy+8} {X(11)},{cy+4.2}" stroke="{L.skin_line}" stroke-width="0.8" fill="none" opacity="0.6"/>
 </g>
 <g id="eyeHappy{side}" display="none">
  <path d="M{cx-12},{cy+3} C{cx-6},{cy-6} {cx+6},{cy-6} {cx+12},{cy+3}" stroke="{L.lash}" stroke-width="2.8" fill="none" stroke-linecap="round"/>
  <path d="M{X(12)},{cy+3} L{X(16)},{cy+0.5}" stroke="{L.lash}" stroke-width="1.6" stroke-linecap="round"/>
 </g>
 <g id="eyeClosed{side}" display="none">
  <path d="M{X(-13)},{cy+1.5} C{X(-6)},{cy+7} {X(7)},{cy+7} {X(14)},{cy+0.5}" stroke="{L.lash}" stroke-width="2.6" fill="none" stroke-linecap="round"/>
  {''.join(f'<path d="M{X(dx)},{cy+5.5-abs(dx-1)*0.18} l{s*1.4},{3}" stroke="{L.lash}" stroke-width="1" stroke-linecap="round"/>' for dx in (-6, -2, 2, 6, 10))}
 </g>
</g>'''

def brows(L):
    c = L.brow
    l = 'M84,97 C91,90.5 103,89 113,92.5 C104,92.5 94,94 86,99.5 Z'
    r = 'M156,97 C149,90.5 137,89 127,92.5 C136,92.5 146,94 154,99.5 Z'
    hair = lambda d, x0, s: d
    return (f'<g id="browL" data-pivot="98,95">{hair(f"<path d=\"{l}\" fill=\"{c}\" opacity=\"0.8\"/>", 87, 1)}</g>'
            f'<g id="browR" data-pivot="142,95">{hair(f"<path d=\"{r}\" fill=\"{c}\" opacity=\"0.8\"/>", 153, -1)}</g>')

def mouth(L):
    x, y = MOUTH_X, MOUTH_Y
    l3 = L.lip[2]
    def closed(w, smile):
        up = f'M{x-w},{y} C{x-w*0.55},{y-3.5} {x-2},{y-4.2} {x},{y-2.6} C{x+2},{y-4.2} {x+w*0.55},{y-3.5} {x+w},{y} C{x+w*0.4},{y+1-smile*0.5} {x-w*0.4},{y+1-smile*0.5} {x-w},{y} Z'
        lo = f'M{x-w+1},{y+0.4} C{x-w*0.4},{y+1.2-smile*0.5} {x+w*0.4},{y+1.2-smile*0.5} {x+w-1},{y+0.4} C{x+w*0.55},{y+6.5} {x-w*0.55},{y+6.5} {x-w+1},{y+0.4} Z'
        return (f'<path d="{lo}" fill="url(#pLipL)"/><path d="{up}" fill="url(#pLipU)"/>'
                f'<path d="M{x-w-0.8},{y-0.3} C{x-w*0.4},{y+1.4-smile*0.6} {x+w*0.4},{y+1.4-smile*0.6} {x+w+0.8},{y-0.3}" stroke="{l3}" stroke-width="1.1" fill="none" stroke-linecap="round"/>'
                f'<ellipse cx="{x+1.5}" cy="{y+3.6}" rx="{w*0.32}" ry="1.1" fill="#FFFFFF" opacity="0.55"/>'
                f'<path d="M{x-w-1.5},{y-0.8} q-1.4,{-1.2-smile} -2,{-2.2-smile}" stroke="{L.skin_line}" stroke-width="0.7" fill="none" opacity="{0.25 + smile*0.1}"/>'
                f'<path d="M{x+w+1.5},{y-0.8} q1.4,{-1.2-smile} 2,{-2.2-smile}" stroke="{L.skin_line}" stroke-width="0.7" fill="none" opacity="{0.25 + smile*0.1}"/>')
    def opened(w, h, round_=False, teeth=True, top=0.0):
        if round_:
            d = f'M{x},{y-h*0.45} C{x+w},{y-h*0.45} {x+w},{y+h} {x},{y+h} C{x-w},{y+h} {x-w},{y-h*0.45} {x},{y-h*0.45} Z'
        else:
            d = f'M{x-w},{y} C{x-w*0.5},{y-2.5+top} {x+w*0.5},{y-2.5+top} {x+w},{y} C{x+w*0.75},{y+h} {x-w*0.75},{y+h} {x-w},{y} Z'
        t = (f'<path d="M{x-w*0.68},{y-0.4} C{x-w*0.3},{y-1.8+top} {x+w*0.3},{y-1.8+top} {x+w*0.68},{y-0.4} L{x+w*0.6},{y+2.4} C{x+w*0.2},{y+1.7} {x-w*0.2},{y+1.7} {x-w*0.6},{y+2.4} Z" fill="#FBF8FF"/>' if teeth and not round_ and h > 5 else '')
        tongue = f'<ellipse cx="{x}" cy="{y+h*0.74}" rx="{w*0.48}" ry="{max(1.3, h*0.2)}" fill="url(#tongue)"/>' if h > 6 else ''
        return (f'<path d="{d}" fill="url(#mouthIn)"/>{t}{tongue}'
                f'<path d="{d}" fill="none" stroke="url(#pLipL)" stroke-width="2.4" stroke-linejoin="round"/>'
                f'<path d="M{x-w*0.5},{y+h+1.6} C{x-w*0.2},{y+h+2.6} {x+w*0.2},{y+h+2.6} {x+w*0.5},{y+h+1.6}" stroke="#FFFFFF" stroke-width="1" opacity="0.4" fill="none"/>')
    parts = {
        'rest': closed(10.5, 0), 'smile': closed(11.5, 2.6), 'big': opened(12.5, 8, top=2.5), 'sad': closed(9.5, -2),
        'a': opened(9.5, 11), 'e': opened(12.5, 5.5, top=1), 'o': opened(6.5, 8, round_=True), 'm': closed(10, -0.5),
        'f': opened(10, 3.6) + f'<path d="M{x-9},{y+2.6} C{x-4},{y+5.6} {x+4},{y+5.6} {x+9},{y+2.6}" stroke="url(#pLipL)" stroke-width="2.8" fill="none" stroke-linecap="round"/>',
        'laugh': opened(13.5, 12, top=3), 'yawn': opened(8, 14, round_=True),
    }
    out = f'<g id="mouth" data-pivot="{x},{y}">'
    for v in art.VISEMES:
        out += f'<g id="mouth_{v}" data-pivot="{x},{y}"{"" if v == "rest" else " display=\"none\""}>{parts[v]}</g>'
    return out + '</g>'

def _lock(rng, x0, y0, x1, y1, w, bend, fill, shine=None, op=1.0):
    mx, my = (x0 + x1) / 2 + bend, (y0 + y1) / 2
    d = (f'M{x0-w},{y0} C{mx-w*0.8},{my} {x1-w*0.3},{y1-12} {x1},{y1} '
         f'C{x1+w*0.25},{y1-12} {mx+w*0.8},{my} {x0+w},{y0} Z')
    s = f'<path d="{d}" fill="{fill}" opacity="{op}"/>'
    if shine:
        s += f'<path d="M{x0+w*0.1},{y0+6} C{mx},{my} {x1},{y1-16} {x1},{y1-4}" stroke="{shine}" stroke-width="0.8" fill="none" opacity="0.35"/>'
    return s

def hair_back(L):
    rng = random.Random(3)
    h1, h2, h3 = L.hair
    mass = 'M58,120 C50,62 84,34 122,34 C162,34 194,62 184,122 C194,176 196,236 186,272 C172,262 160,250 152,226 L90,226 C82,250 68,262 52,272 C44,236 48,176 58,120 Z'
    strands = ''.join(_lock(rng, 64 + i * 8 + rng.uniform(-3, 3), 110 + rng.uniform(-6, 6), 54 + i * 9.5 + rng.uniform(-6, 6), 250 + rng.uniform(-14, 18), 6, rng.uniform(-10, 10), 'url(#hairDeep)', L.hair_shine, 0.75) for i in range(15))
    return f'<g id="hairBack" data-pivot="120,190" data-cache="1"><path d="{mass}" fill="url(#hairDeep)"/>{strands}</g>'

def hair_front(L):
    rng = random.Random(11)
    h1, h2, h3 = L.hair
    left = ''.join(_lock(rng, 78 + i * 2.5, 72 + i * 4, 64 + i * 4 + rng.uniform(-3, 3), 236 + rng.uniform(-12, 8), 8.5, -10 + i * 2, 'url(#hairLock)', L.hair_shine, 0.97) for i in range(4))
    right = ''.join(_lock(rng, 162 - i * 2.5, 72 + i * 4, 176 - i * 4 + rng.uniform(-3, 3), 232 + rng.uniform(-12, 8), 8.5, 10 - i * 2, 'url(#hairDeep)', h1, 0.97) for i in range(4))
    locks = (f'<g id="lockL" data-pivot="76,100" data-cache="1">{left}</g>'
             f'<g id="lockR" data-pivot="164,100" data-cache="1">{right}</g>')
    # a side-swept fringe made of overlapping tapered locks from a parting at the upper left
    # one soft side-swept fringe with a few overlapping layers and gentle tips (parting at the upper left)
    fringe = f'<path d="M70,112 C62,70 92,44 124,44 C158,44 180,70 172,112 C168,96 158,86 146,80 C150,92 148,100 144,106 C138,92 128,84 116,82 C104,84 92,90 84,98 C78,104 74,108 70,112 Z" fill="url(#hair)"/>'
    fringe += f'<path d="M100,50 C90,62 84,80 82,100 C88,88 96,80 106,76 C104,68 102,60 100,50 Z" fill="url(#hairLock)" opacity="0.9"/>'
    fringe += f'<path d="M112,48 C128,58 140,72 146,92 C148,80 146,70 142,62 C134,54 124,50 112,48 Z" fill="{h3}" opacity="0.35"/>'
    fringe += f'<path d="M104,52 C110,64 116,74 124,82 C114,74 106,66 98,60 Z" fill="{L.hair_shine}" opacity="0.18"/>'
    fringe += f'<path d="M80,100 C92,90 104,84 118,80" stroke="{h3}" stroke-width="1" fill="none" opacity="0.35"/>'
    fringe += (f'<path d="M84,66 C100,52 130,48 154,60" stroke="url(#shine)" stroke-width="7" fill="none" stroke-linecap="round"/>'
               f'<path d="M92,58 C110,50 132,50 148,58" stroke="#FFFFFF" stroke-width="1.6" fill="none" opacity="0.6" stroke-linecap="round"/>'
               f'<path d="M170,80 C176,96 176,112 172,124" stroke="url(#pRim)" stroke-width="2" fill="none" opacity="0.9"/>'
               + ''.join(f'<path d="M{100 + i*9},{48 + rng.uniform(-2,2)} q{rng.uniform(-6,6)},{-8 - rng.uniform(0,6)} {rng.uniform(-10,10)},{-12 - rng.uniform(0,6)}" stroke="{h1}" stroke-width="0.6" fill="none" opacity="0.5"/>' for i in range(5)))
    return f'{locks}<g id="fringe" data-pivot="120,60" data-cache="1">{fringe}</g>'

def headphones(L):
    a1, a2 = L.accent
    band = (f'<path d="M64,112 C58,44 182,44 176,112" stroke="#0E0C1C" stroke-width="11" fill="none" stroke-linecap="round"/>'
            f'<path d="M64,112 C58,44 182,44 176,112" stroke="url(#metal)" stroke-width="7" fill="none" stroke-linecap="round"/>'
            f'<path d="M76,70 C92,56 110,52 124,52" stroke="#FFFFFF" stroke-width="1.6" fill="none" opacity="0.85" stroke-linecap="round"/>')
    cups = ''
    for x, sgn in ((48, -1), (164, 1)):
        cups += (f'<ellipse cx="{x+14}" cy="124" rx="15" ry="23" fill="#14122A"/>'
                 f'<ellipse cx="{x+14+sgn*2}" cy="124" rx="13.5" ry="21" fill="url(#metal)"/>'
                 f'<ellipse cx="{x+14+sgn*3}" cy="124" rx="9" ry="14.5" fill="#1A1535"/>')
    leds = ''
    for side, x in (('L', 59), ('R', 181)):
        leds += (f'<g id="led{side}"><ellipse cx="{x}" cy="124" rx="13" ry="19" fill="url(#glow)" opacity="0.55"/>'
                 f'<ellipse cx="{x}" cy="124" rx="7.5" ry="12" fill="none" stroke="{a2}" stroke-width="2.2"/>'
                 f'<ellipse cx="{x}" cy="124" rx="7.5" ry="12" fill="none" stroke="#FFFFFF" stroke-width="0.6" opacity="0.8"/></g>')
    return f'<g id="phones" data-cache="1">{band}{cups}</g>{leds}'

def body(L):
    a1, a2 = L.accent
    c1, c2, c3 = L.cloth
    torso = 'M48,330 C48,262 56,232 72,216 C82,209 94,207 102,207 L138,207 C146,207 158,209 168,216 C184,232 192,262 192,330 Z'
    inner = 'M100,206 C106,226 114,238 120,242 C126,238 134,226 140,206 Z'
    lapelL = 'M100,200 L84,216 C90,240 100,266 106,300 L112,300 C110,268 106,238 114,226 Z'
    lapelR = 'M140,200 L156,216 C150,240 140,266 134,300 L128,300 C130,268 134,238 126,226 Z'
    detail = (f'<path d="{inner}" fill="url(#pInner)"/>'
              f'<path d="M104,206 C110,222 116,232 120,236 C124,232 130,222 136,206" stroke="#FFFFFF" stroke-opacity="0.25" stroke-width="1" fill="none"/>'
              f'<path d="{lapelL}" fill="url(#pPearlV)"/><path d="{lapelR}" fill="url(#pPearl)"/>'
              f'<path d="M84,216 C90,240 100,266 106,300 M156,216 C150,240 140,266 134,300" stroke="{a2}" stroke-width="2.2" fill="none"/>'
              f'<path d="M84,216 C90,240 100,266 106,300" stroke="{a1}" stroke-width="5" fill="none" opacity="0.18" filter="url(#pBlur3)"/>'
              f'<path d="M70,232 C74,262 74,290 72,330" stroke="#FFFFFF" stroke-width="3" fill="none" opacity="0.35" filter="url(#pBlur1)"/>'
              f'<path d="M180,236 C184,266 186,296 186,330" stroke="url(#pRim)" stroke-width="3" fill="none" opacity="0.9"/>'
              # pendant on a fine chain
              f'<path d="M108,196 C110,214 116,228 120,232 C124,228 130,214 132,196" stroke="url(#metal)" stroke-width="0.9" fill="none"/>'
              f'<path d="M120,230 L125,238 L120,250 L115,238 Z" fill="url(#pGem)" stroke="#FFFFFF" stroke-width="0.6"/>'
              f'<path d="M120,230 L122,238 L120,246" stroke="#FFFFFF" stroke-width="0.6" opacity="0.8" fill="none"/>'
              f'<ellipse cx="120" cy="240" rx="9" ry="11" fill="url(#glow)" opacity="0.45"/>')
    collar = (f'<path d="M92,186 C96,206 106,214 112,214 L100,200 C98,196 96,192 92,186 Z" fill="url(#pPearlV)"/>'
              f'<path d="M148,186 C144,206 134,214 128,214 L140,200 C142,196 144,192 148,186 Z" fill="url(#pPearl)"/>'
              f'<path d="M92,186 C96,206 106,214 112,214 M148,186 C144,206 134,214 128,214" stroke="{a2}" stroke-width="1.6" fill="none"/>')
    return (f'<g id="body" data-cache="1"><path d="{torso}" fill="url(#pPearl)"/>'
            f'<path d="M48,330 C48,258 58,228 84,212 L92,212 C74,228 66,262 66,330 Z" fill="#FFFFFF" opacity="0.25"/>'
            f'<path d="M150,236 C158,262 162,296 162,330 L192,330 C192,280 186,248 168,224 Z" fill="{c3}" opacity="0.35"/>'
            f'{detail}</g>'
            f'<g id="neck" data-cache="1"><path d="M108,166 L107,198 C113,206 127,206 133,198 L132,166 Z" fill="url(#neck)"/>'
            f'<path d="M108,172 C114,180 126,180 132,172 L132,184 C126,190 114,190 108,184 Z" fill="{L.skin[2]}" opacity="0.45" filter="url(#pBlur1)"/>'
            f'<path d="M131,170 L131,196" stroke="url(#pRim)" stroke-width="1.6" opacity="0.8"/></g>'
            f'<g id="collar" data-cache="1">{collar}</g>')

def arm(L, side):
    x = SH_L if side == 'L' else SH_R
    a1, a2 = L.accent
    out = -1 if side == 'L' else 1
    c1, c2, c3 = L.cloth
    upper = (f'<circle cx="{x}" cy="{SH_Y}" r="13" fill="url(#pSleeve)"/>'
             f'<path d="M{x-12.5},{SH_Y} L{x-9.5},{EL_Y} L{x+9.5},{EL_Y} L{x+12.5},{SH_Y} Z" fill="url(#pSleeve)"/>'
             f'<path d="M{x+out*11},{SH_Y-4} L{x+out*8.5},{EL_Y}" stroke="{a2}" stroke-width="1.8"/>'
             f'<path d="M{x-out*7},{SH_Y+4} C{x-out*8},{SH_Y+16} {x-out*7},{EL_Y-12} {x-out*6},{EL_Y-2}" stroke="#FFFFFF" stroke-width="2" stroke-opacity="0.45" fill="none" stroke-linecap="round"/>')
    fore = (f'<circle cx="{x}" cy="{EL_Y}" r="9.5" fill="url(#pSleeve)"/>'
            f'<path d="M{x-9.5},{EL_Y} L{x-8},{HAND_Y-2} L{x+8},{HAND_Y-2} L{x+9.5},{EL_Y} Z" fill="url(#pSleeve)"/>'
            f'<path d="M{x+out*8.5},{EL_Y} L{x+out*7.5},{HAND_Y-6}" stroke="{a2}" stroke-width="1.6"/>'
            f'<path d="M{x-8.5},{HAND_Y-8} L{x+8.5},{HAND_Y-8} L{x+8},{HAND_Y} L{x-8},{HAND_Y} Z" fill="url(#pPearlV)"/>'
            f'<path d="M{x-8.5},{HAND_Y-8} L{x+8.5},{HAND_Y-8}" stroke="{a2}" stroke-width="1.6"/>')
    hands = ''.join(art.hand(L, side, h, x) for h in art.HANDS)
    return (f'<g id="arm{side}" data-pivot="{x},{SH_Y}">{upper}'
            f'<g id="fore{side}" data-pivot="{x},{EL_Y}">{hands}{fore}</g></g>')

def character(L, preview_bg=True):
    bg = ('<rect data-preview="1" width="240" height="300" fill="#262E4A"/>' if preview_bg else '')
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 240 300" width="720" height="900"><defs>{defs(L)}</defs>
{bg}
{hair_back(L) if L.hair_style == 'long' else art.hair_back(L)}
{body(L) if L.outfit == 'jacket' else art.body(L)}
<g id="head" data-pivot="120,190">
{face_base(L)}
{eye(L, EYE_L, 'L')}
{eye(L, EYE_R, 'R')}
{mouth(L)}
{hair_front(L) if L.hair_style == 'long' else art.hair_front(L)}
{brows(L)}
{art.glasses(L)}
{headphones(L) if L.accessory == 'studio' else art.headphones(L)}
</g>
{arm(L, 'L') if L.outfit == 'jacket' else art.arm(L, 'L')}
{arm(L, 'R') if L.outfit == 'jacket' else art.arm(L, 'R')}
</svg>'''

NOVA = Look(id='nova', name='Nova',
            skin=('#FFEDE3', '#F6CDBA', '#D69A8A'), skin_line='#B06E66', lip=('#E98597', '#C75670', '#8E3550'), blush='#FF9AAE',
            iris=('#E4D8FF', '#A07CFF', '#5A2FD0', '#22105E'), lash='#1A0F34', brow='#3B2470',
            hair=('#8A62E8', '#4C2BA6', '#1E0F4E'), hair_shine='#F0E8FF',
            cloth=('#ECEAF6', '#C9C6DC', '#8E8AAE'), accent=('#B8A0FF', '#7B4CE8'), metal=('#FFFFFF', '#B9BCD2', '#F2F3FA', '#686C8C'),
            hair_style='long', outfit='jacket', accessory='studio')

if __name__ == '__main__':
    import sys, subprocess
    out = sys.argv[1] if len(sys.argv) > 1 else '/tmp/premium-nova.svg'
    open(out, 'w').write(character(NOVA))
    subprocess.run(['rsvg-convert', '-w', '720', out, '-o', out.replace('.svg', '.png')], check=True)
    print(out.replace('.svg', '.png'))
