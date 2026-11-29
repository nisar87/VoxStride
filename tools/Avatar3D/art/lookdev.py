"""Consistent look-dev: the same cameras, lights and settings for every variant, so comparisons are fair.

Cameras are framed from the head bone, so changes to the character don't move the framing.
Lighting follows the references: warm soft key from the front-left, lavender rim from behind-right,
cool fill, and a soft top light for hair sheen.
"""
import bpy, math, os
from mathutils import Vector
from artkit import log

SHOTS = {   # name: (yaw degrees, framing)
    'face-front': (0, 'face'), 'face-34': (32, 'face'), 'face-side': (88, 'face'),
    'bust-front': (0, 'bust'), 'bust-34': (30, 'bust'), 'body-front': (0, 'body'), 'body-34': (35, 'body'), 'back-34': (150, 'bust'),
}

def head_point(rig):
    b = rig.pose.bones.get('head') or next(b for b in rig.pose.bones if 'head' in b.name.lower())
    m = rig.matrix_world
    return m @ b.head, m @ b.tail

def face_anchor(rig):
    """The point between the eyes (world), from the eye mesh; falls back to the head bone."""
    eyes = next((o for o in bpy.data.objects if o.type == 'MESH' and o.parent == rig and 'poly' in o.name), None)
    if eyes:
        dg = bpy.context.evaluated_depsgraph_get(); ev = eyes.evaluated_get(dg); me = ev.to_mesh()
        c = sum((ev.matrix_world @ v.co for v in me.vertices), Vector()) / len(me.vertices); ev.to_mesh_clear(); return c
    h0, h1 = head_point(rig); return h0 + (h1 - h0) * 0.45 + Vector((0, -0.08, 0))

def setup(rig, *, samples=40, res=(480, 600), world=(0.06, 0.05, 0.09)):
    s = bpy.context.scene
    for o in [o for o in bpy.data.objects if o.type in ('LIGHT', 'CAMERA')]: bpy.data.objects.remove(o)
    h0, h1 = head_point(rig); top = h1.z + 0.06; eye = face_anchor(rig).z
    def light(name, kind, loc, energy, color, size=1.0, aim=None):
        l = bpy.data.lights.new(name, kind); l.energy = energy; l.color = color
        if kind == 'AREA': l.size = size
        o = bpy.data.objects.new(name, l); o.location = loc; s.collection.objects.link(o)
        tgt = Vector(aim or (0, -0.05, eye)); o.rotation_euler = (tgt - o.location).to_track_quat('-Z', 'Y').to_euler(); return o
    light('key', 'AREA', (-0.85, -1.1, eye + 0.45), 70, (1.0, 0.89, 0.80), 1.1)
    light('fill', 'AREA', (1.1, -0.9, eye - 0.1), 18, (0.95, 0.90, 1.0), 1.6)
    light('rim', 'AREA', (0.75, 0.95, eye + 0.25), 120, (0.66, 0.50, 1.0), 0.7)
    light('rim2', 'AREA', (-0.8, 0.8, eye + 0.1), 70, (0.80, 0.62, 1.0), 0.7)
    light('top', 'AREA', (0, -0.2, top + 0.9), 55, (1.0, 0.97, 1.0), 0.8, aim=(0, 0, top))
    cam = bpy.data.objects.new('cam', bpy.data.cameras.new('cam')); s.collection.objects.link(cam); s.camera = cam
    w = s.world or bpy.data.worlds.new('w'); s.world = w; w.use_nodes = True
    w.node_tree.nodes['Background'].inputs[0].default_value = (*world, 1); w.node_tree.nodes['Background'].inputs[1].default_value = 1.0
    s.render.engine = 'CYCLES'; s.cycles.samples = samples; s.cycles.use_denoising = True
    s.cycles.device = 'CPU'; s.render.resolution_x, s.render.resolution_y = res; s.render.film_transparent = True
    s.view_settings.view_transform = 'AgX'; s.view_settings.look = 'AgX - Medium High Contrast'; s.view_settings.exposure = -1.3
    s.cycles.max_bounces = 6; s.cycles.transparent_max_bounces = 24
    return cam, h0, h1

def frame(cam, anchor, yaw, kind):
    # orbit around a pivot inside the head (behind the eyes), aiming at the face region
    pivot = anchor + Vector((0, 0.07, 0))
    lens, dist, dz, aim_dz = {'face': (85, 0.70, 0.0, -0.025), 'bust': (70, 1.15, -0.10, -0.13),
                              'body': (50, 3.0, -0.62, -0.72)}[kind]
    a = math.radians(yaw); cam.data.lens = lens
    cam.location = pivot + Vector((math.sin(a) * dist, -math.cos(a) * dist, dz))
    aim = pivot + Vector((math.sin(a) * -0.05, -math.cos(a) * -0.05, aim_dz)) if kind == 'face' else pivot + Vector((0, 0, aim_dz))
    cam.rotation_euler = (aim - cam.location).to_track_quat('-Z', 'Y').to_euler()

def render_shots(rig, outdir, names, prefix='', **kw):
    os.makedirs(outdir, exist_ok=True)
    cam, h0, h1 = setup(rig, **{k: v for k, v in kw.items() if k in ('samples', 'res', 'world')})
    out = []
    anchor = face_anchor(rig)
    for n in names:
        yaw, kind = SHOTS[n]
        if kind == 'body': relaxed_pose(rig)
        frame(cam, anchor, yaw, kind)
        p = os.path.join(outdir, f'{prefix}{n}.png'); bpy.context.scene.render.filepath = p
        bpy.ops.render.render(write_still=True); out.append(p); log('rendered', p)
    return out


def relaxed_pose(rig, arm_down=52, elbow=12):
    """Presentation pose for full-body shots (the rest pose stays the A-pose): arms down, a soft elbow bend."""
    import math
    from mathutils import Matrix
    pb = rig.pose.bones
    for s, sign in (('l', 1), ('r', -1)):
        for name, ang in ((f'upperarm_{s}', arm_down), (f'lowerarm_{s}', -elbow)):
            b = pb.get(name)
            if not b: continue
            bpy.context.view_layer.update()
            axis = Matrix.Rotation(math.radians(ang * sign), 4, 'Y')
            head = b.head.copy()
            b.matrix = Matrix.Translation(head) @ axis @ Matrix.Translation(-head) @ b.matrix
    bpy.context.view_layer.update()
