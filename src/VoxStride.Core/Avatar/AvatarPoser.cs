using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace VoxStride.Core.Avatar;

/// <summary>What the character should do this frame, independent of any renderer.
/// Bone rotations are "normalized": given in world axes at rest (+X = the character's left, +Y up, +Z forward), like three-vrm.</summary>
public sealed class AvatarRigPose
{
    public Dictionary<string, Quaternion> Bones { get; } = new(StringComparer.Ordinal);
    public Vector3 HipsOffset { get; set; }
    public float LookYaw { get; set; }     // degrees, + = the character's left
    public float LookPitch { get; set; }   // degrees, + = up
    public Dictionary<string, float> Expressions { get; } = new(StringComparer.Ordinal);

    public void Rotate(string bone, Quaternion q) => Bones[bone] = Bones.TryGetValue(bone, out var p) ? q * p : q;
    public void Express(string name, float w) { if (w > 0.001f) Expressions[name] = Math.Clamp((Expressions.TryGetValue(name, out var p) ? p : 0) + w, 0, 1); }
}

/// <summary>Evaluates a rigged character: humanoid pose, look-at, node constraints, spring bones (hair, cloth) and face shapes.
/// Output is per-node world matrices and per-primitive morph weights; any renderer can draw from that.</summary>
/// <summary>Per-material values after VRM 1.0 material colour and texture transform binds (base values when no expression
/// changes the material). UvST = (scale.x, scale.y, offset.x, offset.y).</summary>
public struct AvatarMaterialState
{
    public Vector4 BaseColor; public Vector3 Emissive, Shade, Rim, Outline; public Vector4 UvST;
}

public sealed class AvatarPoser
{
    public AvatarModel Model { get; }
    private readonly Quaternion[] _restWorldRot;
    private readonly Vector3[] _t; private readonly Quaternion[] _r; private readonly Vector3[] _s;
    public Matrix4x4[] World { get; }
    private readonly int[] _depthOrder;
    private readonly NodeConstraint[] _constraints;
    private readonly List<SpringState> _springs = [];
    private readonly Dictionary<(int Node, int Index), float> _morph = [];
    private readonly HashSet<string> _mouthNames = ["aa", "ih", "ou", "ee", "oh"];
    private readonly HashSet<string> _blinkNames = ["blink", "blinkLeft", "blinkRight"];
    private readonly HashSet<string> _lookNames = ["lookUp", "lookDown", "lookLeft", "lookRight"];
    private bool _springsPrimed;

    /// <summary>Weights of each morph target for each primitive (same order as Model.Primitives), recomputed by Update.</summary>
    public float[][] MorphWeights { get; }
    /// <summary>One entry per model material: colours and UV transform after material/texture expression binds.</summary>
    public AvatarMaterialState[] MaterialStates { get; }

    public AvatarPoser(AvatarModel model)
    {
        Model = model;
        var n = model.Nodes.Length;
        _t = new Vector3[n]; _r = new Quaternion[n]; _s = new Vector3[n]; World = new Matrix4x4[n]; _restWorldRot = new Quaternion[n];
        var depth = new int[n];
        for (var i = 0; i < n; i++) { var k = i; while (model.Nodes[k].Parent >= 0) { k = model.Nodes[k].Parent; depth[i]++; } }
        _depthOrder = [.. Enumerable.Range(0, n).OrderBy(i => depth[i])];
        foreach (var i in _depthOrder)
        {
            var nd = model.Nodes[i];
            _restWorldRot[i] = nd.Parent < 0 ? nd.Rotation : _restWorldRot[nd.Parent] * nd.Rotation;
        }
        _constraints = [.. model.Constraints.OrderBy(c => depth[c.Node])];
        MorphWeights = [.. model.Primitives.Select(p => new float[p.Targets.Length])];
        MaterialStates = new AvatarMaterialState[model.Materials.Length];
        ResetMaterials();
        Reset();
        ComputeWorld();
        foreach (var chain in model.Springs)
            for (var k = 0; k + 1 < chain.Joints.Length; k++)
            {
                var head = chain.Joints[k].Node; var tail = chain.Joints[k + 1].Node;
                var axis = model.Nodes[tail].Translation * model.Nodes[tail].Scale;
                var len = Vector3.Distance(World[head].Translation, World[tail].Translation);
                if (axis.LengthSquared() < 1e-12f || len < 1e-6f) continue;
                _springs.Add(new SpringState(chain, chain.Joints[k], head, Vector3.Normalize(axis), len, model.Nodes[head].Rotation, World[tail].Translation));
            }
    }

    private void Reset()
    {
        foreach (var nd in Model.Nodes) { _t[nd.Index] = nd.Translation; _r[nd.Index] = nd.Rotation; _s[nd.Index] = nd.Scale; }
    }

    private Matrix4x4 Local(int i) => Matrix4x4.CreateScale(_s[i]) * Matrix4x4.CreateFromQuaternion(_r[i]) * Matrix4x4.CreateTranslation(_t[i]);

    private void ComputeWorld()
    {
        foreach (var i in _depthOrder)
        {
            var p = Model.Nodes[i].Parent;
            World[i] = p < 0 ? Local(i) : Local(i) * World[p];
        }
    }

    private void UpdateSubtree(int i)
    {
        var p = Model.Nodes[i].Parent;
        World[i] = p < 0 ? Local(i) : Local(i) * World[p];
        foreach (var c in Model.Nodes[i].Children) UpdateSubtree(c);
    }

    private Quaternion WorldRot(int i)
    {
        var q = Quaternion.Identity;
        for (var k = i; k >= 0; k = Model.Nodes[k].Parent) q = _r[k] * q;
        return q;
    }

    /// <summary>Converts a normalized (world-axes) rotation for a bone into its local rotation.</summary>
    private Quaternion FromNormalized(int node, Quaternion q)
    {
        var rw = _restWorldRot[node];
        return Model.Nodes[node].Rotation * Quaternion.Conjugate(rw) * q * rw;
    }

    /// <summary>Resets springs (after a teleport, a big size change or a new character).</summary>
    public void ResetPhysics() => _springsPrimed = false;

    public void Update(AvatarRigPose pose, float dt)
    {
        Reset();
        foreach (var (bone, q) in pose.Bones)
        {
            var node = Model.Bone(bone);
            if (node >= 0) _r[node] = FromNormalized(node, Quaternion.Normalize(q));
        }
        var hips = Model.Bone("hips");
        if (hips >= 0) _t[hips] += pose.HipsOffset;
        // look-at (bone type) before world, since eyes are ordinary nodes
        var lookBlocked = pose.Expressions.Where(e => Model.Expressions.TryGetValue(e.Key, out var x) && x.OverrideLookAt != "none" && e.Value > 0).Select(e => Model.Expressions[e.Key].OverrideLookAt == "block" ? 1f : e.Value).DefaultIfEmpty(0).Max();
        var yaw = pose.LookYaw * (1 - lookBlocked); var pitch = pose.LookPitch * (1 - lookBlocked);
        var exprWeights = new Dictionary<string, float>(pose.Expressions, StringComparer.Ordinal);
        if (Model.LookAt is { } la)
        {
            if (la.Type == "bone")
            {
                ApplyEye("leftEye", yaw, pitch, la, left: true);
                ApplyEye("rightEye", yaw, pitch, la, left: false);
            }
            else
            {
                Map(exprWeights, yaw > 0 ? "lookLeft" : "lookRight", Math.Min(Math.Abs(yaw), la.HorizontalOuterMax) / la.HorizontalOuterMax * la.HorizontalOuterScale);
                Map(exprWeights, pitch > 0 ? "lookUp" : "lookDown", Math.Min(Math.Abs(pitch), pitch > 0 ? la.VerticalUpMax : la.VerticalDownMax) / (pitch > 0 ? la.VerticalUpMax : la.VerticalDownMax) * (pitch > 0 ? la.VerticalUpScale : la.VerticalDownScale));
            }
        }
        ComputeWorld();
        foreach (var c in _constraints) ApplyConstraint(c);
        Springs(Math.Clamp(dt, 0, 0.1f));
        Faces(exprWeights);
    }

    private static void Map(Dictionary<string, float> w, string name, float value) { if (value > 0.001f) w[name] = Math.Clamp(value, 0, 1); }

    private void ApplyEye(string bone, float yaw, float pitch, LookAtSettings la, bool left)
    {
        var node = Model.Bone(bone); if (node < 0) return;
        // looking toward the eye's own side is "outer"
        var outer = left ? yaw > 0 : yaw < 0;
        var (hMax, hScale) = outer ? (la.HorizontalOuterMax, la.HorizontalOuterScale) : (la.HorizontalInnerMax, la.HorizontalInnerScale);
        var y = Math.Sign(yaw) * Math.Min(Math.Abs(yaw), hMax) / hMax * hScale;
        var (vMax, vScale) = pitch > 0 ? (la.VerticalUpMax, la.VerticalUpScale) : (la.VerticalDownMax, la.VerticalDownScale);
        var p = Math.Sign(pitch) * Math.Min(Math.Abs(pitch), vMax) / vMax * vScale;
        var q = Quaternion.CreateFromYawPitchRoll(Deg(y), -Deg(p), 0);
        _r[node] = FromNormalized(node, q);
    }

    private static float Deg(float d) => d * MathF.PI / 180f;

    // ---------- VRMC_node_constraint (same maths as three-vrm) ----------
    private void ApplyConstraint(NodeConstraint c)
    {
        var dstRest = Model.Nodes[c.Node].Rotation; var srcRest = Model.Nodes[c.Source].Rotation;
        Quaternion target;
        switch (c.Kind)
        {
            case ConstraintKind.Rotation:
                target = dstRest * (Quaternion.Inverse(srcRest) * _r[c.Source]);
                break;
            case ConstraintKind.Roll:
            {
                var invSrcRestMulDstRest = Quaternion.Inverse(srcRest) * dstRest;
                var delta = Quaternion.Inverse(dstRest) * _r[c.Source] * invSrcRestMulDstRest;
                var n1 = Vector3.Transform(c.Axis, delta);
                target = dstRest * FromTo(n1, c.Axis) * delta;
                break;
            }
            default: // aim
            {
                var parent = Model.Nodes[c.Node].Parent;
                var parentWorld = parent < 0 ? Quaternion.Identity : WorldRot(parent);
                var from = Vector3.Transform(c.Axis, parentWorld * dstRest);
                var to = World[c.Source].Translation - World[c.Node].Translation;
                if (to.LengthSquared() < 1e-12f) return;
                target = Quaternion.Inverse(parentWorld) * FromTo(Vector3.Normalize(from), Vector3.Normalize(to)) * parentWorld * dstRest;
                break;
            }
        }
        _r[c.Node] = Quaternion.Normalize(Quaternion.Slerp(dstRest, Quaternion.Normalize(target), c.Weight));
        UpdateSubtree(c.Node);
    }

    public static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        a = Vector3.Normalize(a); b = Vector3.Normalize(b);
        var d = Vector3.Dot(a, b);
        if (d > 0.999999f) return Quaternion.Identity;
        if (d < -0.999999f)
        {
            var axis = Vector3.Cross(Vector3.UnitX, a); if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(Vector3.UnitY, a);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        var c = Vector3.Cross(a, b);
        return Quaternion.Normalize(new Quaternion(c, 1 + d));
    }

    // ---------- VRMC_springBone ----------
    private sealed class SpringState(SpringChain chain, SpringJoint joint, int head, Vector3 axis, float length, Quaternion initialLocal, Vector3 tail)
    {
        public SpringChain Chain = chain; public SpringJoint Joint = joint; public int Head = head; public Vector3 Axis = axis; public float Length = length;
        public Quaternion InitialLocal = initialLocal; public Vector3 Current = tail, Previous = tail;
    }

    private void Springs(float dt)
    {
        if (_springs.Count == 0) return;
        if (!_springsPrimed)
        {
            foreach (var s in _springs) { s.Current = s.Previous = World[s.Head].Translation + Vector3.Transform(s.Axis * s.Length, WorldRot(s.Head)); }
            _springsPrimed = true;
        }
        var steps = Math.Max(1, (int)MathF.Ceiling(dt / (1f / 60f)));
        var h = dt / steps;
        for (var step = 0; step < steps; step++)
            foreach (var s in _springs)
            {
                var parent = Model.Nodes[s.Head].Parent;
                var parentRot = parent < 0 ? Quaternion.Identity : WorldRot(parent);
                var head = World[s.Head].Translation;
                var inertia = (s.Current - s.Previous) * (1 - s.Joint.DragForce);
                var stiff = Vector3.Transform(s.Axis, parentRot * s.InitialLocal) * s.Joint.Stiffness * h;
                var gravity = s.Joint.GravityDir * s.Joint.GravityPower * h;
                var next = s.Current + inertia + stiff + gravity;
                next = head + SafeNormalize(next - head) * s.Length;
                foreach (var ci in s.Chain.Colliders) next = Collide(Model.Colliders[ci], next, s.Joint.HitRadius, head, s.Length);
                s.Previous = s.Current; s.Current = next;
                var to = Vector3.Transform(next - head, Quaternion.Inverse(parentRot * s.InitialLocal));
                _r[s.Head] = Quaternion.Normalize(s.InitialLocal * FromTo(s.Axis, to));
                UpdateSubtree(s.Head);
            }
    }

    private Vector3 Collide(SpringCollider c, Vector3 p, float hit, Vector3 head, float len)
    {
        var w = World[c.Node];
        var a = Vector3.Transform(c.Offset, w);
        var center = a;
        if (c.Tail is { } tl)
        {
            var b = Vector3.Transform(tl, w); var ab = b - a; var t = ab.LengthSquared() < 1e-12f ? 0 : Math.Clamp(Vector3.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
            center = a + ab * t;
        }
        var r = c.Radius + hit;
        var d = p - center;
        if (d.LengthSquared() >= r * r) return p;
        var pushed = center + SafeNormalize(d) * r;
        return head + SafeNormalize(pushed - head) * len;
    }

    private static Vector3 SafeNormalize(Vector3 v) => v.LengthSquared() < 1e-12f ? Vector3.UnitY * -1 : Vector3.Normalize(v);

    // ---------- expressions -> morph weights ----------
    private void Faces(Dictionary<string, float> weights)
    {
        float blinkScale = 1, mouthScale = 1, lookScale = 1;
        foreach (var (name, w0) in weights)
        {
            if (!Model.Expressions.TryGetValue(name, out var e) || w0 <= 0) continue;
            var w = e.IsBinary ? (w0 > 0.5f ? 1 : 0) : w0;
            if (w <= 0) continue;
            blinkScale = Math.Min(blinkScale, e.OverrideBlink switch { "block" => 0, "blend" => 1 - w, _ => 1 });
            mouthScale = Math.Min(mouthScale, e.OverrideMouth switch { "block" => 0, "blend" => 1 - w, _ => 1 });
            lookScale = Math.Min(lookScale, e.OverrideLookAt switch { "block" => 0, "blend" => 1 - w, _ => 1 });
        }
        _morph.Clear(); _matExprs.Clear();
        foreach (var (name, w0) in weights)
        {
            if (!Model.Expressions.TryGetValue(name, out var e)) continue;
            var w = e.IsBinary ? (w0 > 0.5f ? 1 : 0) : Math.Clamp(w0, 0, 1);
            if (_blinkNames.Contains(name)) w *= blinkScale;
            else if (_mouthNames.Contains(name)) w *= mouthScale;
            else if (_lookNames.Contains(name)) w *= lookScale;
            if (w <= 0) continue;
            foreach (var b in e.Binds) _morph[(b.Node, b.Index)] = (_morph.TryGetValue((b.Node, b.Index), out var x) ? x : 0) + b.Weight * w;
            if (e.ColorBinds.Length > 0 || e.TextureBinds.Length > 0) _matExprs.Add((e, w));
        }
        Materials();
        for (var i = 0; i < Model.Primitives.Length; i++)
        {
            var p = Model.Primitives[i]; var mw = MorphWeights[i];
            for (var t = 0; t < mw.Length; t++) mw[t] = _morph.TryGetValue((p.Node, t), out var v) ? Math.Clamp(v, 0, 1) : 0;
        }
    }

    private readonly List<(AvatarExpression E, float W)> _matExprs = [];

    /// <summary>Status tint for luminous parts only (materials with emission: a digital face, eye lights, light accents), e.g.
    /// red while the microphone is muted. Lit surfaces (skin, cloth, metal) never change; unlit display lights change their
    /// base colour too, as that is what shows. Amount 0 = original colours.</summary>
    public Vector3 EmissiveTint { get; set; } = new(1f, 0.13f, 0.1f);
    public float EmissiveTintAmount { get; set; }

    /// <summary>True when the model has glowing eyes of their own: then only the eyes carry the status colour (owner 2026-12-04).</summary>
    public bool HasEyeLights => Model.EyeMaterials.Length > 0;

    /// <summary>True when the model has luminous parts to carry a status colour (a digital face or light accents).</summary>
    public bool HasLuminousParts => Model.Materials.Any(m => MathF.Max(m.Emissive.X, MathF.Max(m.Emissive.Y, m.Emissive.Z)) > 0.05f);
    /// <summary>Some of the character's own glowing parts are already red or rose (Scarlett's pink face and ruby accents), so
    /// the red "mic muted" tint alone could be mistaken for normal: the app then also shows the crossed-mic symbol.</summary>
    public bool LuminousLooksRed => Model.Materials.Any(m =>
    {
        var e = m.Emissive; var max = MathF.Max(e.X, MathF.Max(e.Y, e.Z));
        return max > 0.05f && e.X >= max - 1e-4f && e.Y < e.X * 0.75f;          // red-dominant hue (red, rose, pink)
    });
    /// <summary>0…1: a soft blush on the glowing parts (warmer and a little brighter); 0 restores them exactly. Applied before
    /// the status tint, so a muted character is red whatever its mood.</summary>
    public float BlushAmount { get; set; }
    public Vector3 BlushColor { get; set; } = new(1f, 0.42f, 0.58f);

    private void ResetMaterials()
    {
        for (var i = 0; i < MaterialStates.Length; i++)
        {
            var m = Model.Materials[i];
            MaterialStates[i] = new AvatarMaterialState { BaseColor = m.BaseColor, Emissive = m.Emissive, Shade = m.ShadeColor, Rim = m.RimColor, Outline = m.OutlineColor, UvST = new Vector4(1, 1, 0, 0) };
        }
    }

    // VRM 1.0: value = base + Σ (target − base)·w for colours; scale = 1 + Σ (s − 1)·w and offset = Σ o·w for textures
    private void Materials()
    {
        ResetMaterials();
        foreach (var (e, w) in _matExprs)
        {
            foreach (var c in e.ColorBinds)
            {
                ref var st = ref MaterialStates[c.Material]; var m = Model.Materials[c.Material]; var t3 = new Vector3(c.Target.X, c.Target.Y, c.Target.Z);
                switch (c.Type)
                {
                    case "color": st.BaseColor += (c.Target - m.BaseColor) * w; break;
                    case "emissionColor": st.Emissive += (t3 - m.Emissive) * w; break;
                    case "shadeColor": st.Shade += (t3 - m.ShadeColor) * w; break;
                    case "rimColor": st.Rim += (t3 - m.RimColor) * w; break;
                    case "outlineColor": st.Outline += (t3 - m.OutlineColor) * w; break;
                }
            }
            foreach (var b in e.TextureBinds)
            {
                ref var st = ref MaterialStates[b.Material];
                st.UvST += new Vector4((b.Scale.X - 1) * w, (b.Scale.Y - 1) * w, b.Offset.X * w, b.Offset.Y * w);
            }
        }
        var tint = Math.Clamp(EmissiveTintAmount, 0, 1);
        var blush = Math.Clamp(BlushAmount, 0, 1) * (1 - tint);
        for (var i = 0; i < MaterialStates.Length; i++)
        {
            ref var st = ref MaterialStates[i];
            st.BaseColor = Vector4.Clamp(st.BaseColor, Vector4.Zero, new Vector4(float.MaxValue));
            var glow = MathF.Max(st.Emissive.X, MathF.Max(st.Emissive.Y, st.Emissive.Z));
            if (blush > 0.001f && glow > 0.05f) { st.Emissive = Vector3.Lerp(st.Emissive, BlushColor * MathF.Min(1f, glow * 1.25f), blush * 0.45f); glow = MathF.Max(st.Emissive.X, MathF.Max(st.Emissive.Y, st.Emissive.Z)); }
            if (tint <= 0 || glow <= 0.05f) continue;
            if (HasEyeLights && Array.IndexOf(Model.EyeMaterials, i) < 0) continue;     // muted = red eyes only, accents unchanged
            st.Emissive = Vector3.Lerp(st.Emissive, EmissiveTint * glow, tint);                  // same brightness, status colour
            if (Model.Materials[i].Unlit)
            {
                // display lights drawn unlit (a digital face, eye lights) show their base colour: tint that too
                var b = new Vector3(st.BaseColor.X, st.BaseColor.Y, st.BaseColor.Z);
                var v = Vector3.Lerp(b, EmissiveTint * MathF.Max(b.X, MathF.Max(b.Y, b.Z)), tint);
                st.BaseColor = new Vector4(v, st.BaseColor.W);
            }
        }
    }

    /// <summary>Skinning matrices for a skin: inverseBind × jointWorld (row-vector convention, v' = v × M).</summary>
    public void JointMatrices(int skin, Span<Matrix4x4> into)
    {
        var s = Model.Skins[skin];
        for (var k = 0; k < s.Joints.Length; k++) into[k] = s.InverseBind[k] * World[s.Joints[k]];
    }

    /// <summary>CPU reference: posed positions/normals of one primitive (used for tests, thumbnails and hit testing).</summary>
    public (float[] Positions, float[] Normals) Skin(int primitive)
    {
        var p = Model.Primitives[primitive]; var mw = MorphWeights[primitive];
        var pos = (float[])p.Positions.Clone(); var nrm = (float[])p.Normals.Clone();
        for (var t = 0; t < mw.Length; t++)
        {
            if (mw[t] == 0) continue;
            var tp = p.Targets[t].Positions; var tn = p.Targets[t].Normals;
            for (var k = 0; k < pos.Length; k++) pos[k] += tp[k] * mw[t];
            if (tn is not null) for (var k = 0; k < nrm.Length; k++) nrm[k] += tn[k] * mw[t];
        }
        Matrix4x4[] mats;
        if (p.Skin >= 0) { mats = new Matrix4x4[Model.Skins[p.Skin].Joints.Length]; JointMatrices(p.Skin, mats); }
        else mats = [World[p.Node]];
        for (var v = 0; v < p.VertexCount; v++)
        {
            Matrix4x4 m;
            if (p.Skin >= 0)
            {
                m = default;
                for (var k = 0; k < 4; k++) { var w = p.Weights![v * 4 + k]; if (w != 0) m += mats[(int)p.Joints![v * 4 + k]] * w; }
            }
            else m = mats[0];
            var x = Vector3.Transform(new Vector3(pos[v * 3], pos[v * 3 + 1], pos[v * 3 + 2]), m);
            var n = Vector3.TransformNormal(new Vector3(nrm[v * 3], nrm[v * 3 + 1], nrm[v * 3 + 2]), m);
            n = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
            pos[v * 3] = x.X; pos[v * 3 + 1] = x.Y; pos[v * 3 + 2] = x.Z; nrm[v * 3] = n.X; nrm[v * 3 + 1] = n.Y; nrm[v * 3 + 2] = n.Z;
        }
        return (pos, nrm);
    }
}
