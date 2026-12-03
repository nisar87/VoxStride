using System;
using System.Collections.Generic;
using System.Numerics;
using VoxStride.Core.Live;

namespace VoxStride.Core.Avatar;

/// <summary>
/// Turns the renderer-independent <see cref="CompanionPose"/> (the same one the 2D characters use) into a 3D rig pose:
/// two-bone arm IK with natural elbows, articulated fingers, head/neck/spine, breathing, gaze and VRM expressions with visemes.
/// All the behaviour (states, gestures, moods, lip sync, verified-only celebrations) stays in CompanionMotion.
/// </summary>
public sealed class AvatarAnimator
{
    private readonly AvatarModel _m;
    private readonly Arm _armR, _armL;   // the character's right arm is on the left of the screen
    private readonly float _scale;       // metres per 2D drawing unit, vertically (from arm length)
    private readonly float _scaleX;      // horizontally (the 2D art has short arms and wide shoulders, so widths are scaled by the shoulders)
    private readonly Dictionary<string, Vector3> _thumbRest = [];

    private sealed record Arm(string Side, Vector3 Shoulder, Vector3 Elbow, Vector3 Hand, float Upper, float Lower, float Out);

    public AvatarAnimator(AvatarModel model)
    {
        _m = model;
        var poser = new AvatarPoser(model); // rest pose world positions
        Vector3 P(string b) => model.Bone(b) is var n and >= 0 ? poser.World[n].Translation : Vector3.Zero;
        Arm Make(string side, float outward) => new(side, P(side + "UpperArm"), P(side + "LowerArm"), P(side + "Hand"),
            Vector3.Distance(P(side + "UpperArm"), P(side + "LowerArm")), Vector3.Distance(P(side + "LowerArm"), P(side + "Hand")), outward);
        _armR = Make("right", -1); _armL = Make("left", +1);
        _scale = (float)((_armR.Upper + _armR.Lower) / (CompanionMotion.UpperArm + CompanionMotion.Forearm)) * 0.86f;
        _scaleX = Math.Abs(_armL.Shoulder.X - _armR.Shoulder.X) / (float)(CompanionMotion.ShoulderRight.X - CompanionMotion.ShoulderLeft.X) * 1.45f;
        foreach (var side in new[] { "left", "right" })
        {
            var a = P(side + "ThumbProximal"); var b = P(side + "ThumbDistal");
            if (a != b) _thumbRest[side] = Vector3.Normalize(b - a);
        }
    }

    public AvatarRigPose Pose(CompanionPose p, double t, float blink, float intensity = 1)
    {
        var r = new AvatarRigPose();
        // ---- body ----
        var breath = (float)Math.Sin(t * 2 * Math.PI / 4.2) * 0.012f * intensity;
        r.HipsOffset = new Vector3(0, (float)-p.BodyY * _scale * 0.5f, 0);
        var lean = Deg(-p.BodyLean * 0.8);
        r.Rotate("spine", Quaternion.CreateFromAxisAngle(Vector3.UnitZ, lean * 0.5f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, breath * 0.6f));
        r.Rotate("chest", Quaternion.CreateFromAxisAngle(Vector3.UnitZ, lean * 0.3f) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -breath));
        if (_m.Bone("upperChest") >= 0) r.Rotate("upperChest", Quaternion.CreateFromAxisAngle(Vector3.UnitX, -breath * 0.8f));
        // ---- head: tilt (roll), nod (pitch) and a little turn toward where the eyes look ----
        var look = p.Look ?? new Pt(0, 0);
        var roll = Deg(-p.HeadTilt); var pitch = Deg(p.HeadNod * 1.6); var yaw = Deg(look.X * 2.2);
        var headQ = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, roll);
        r.Rotate("neck", Quaternion.Slerp(Quaternion.Identity, headQ, 0.4f));
        r.Rotate("head", Quaternion.Slerp(Quaternion.Identity, headQ, 0.6f));
        r.LookYaw = (float)(look.X * 4.5); r.LookPitch = (float)(-look.Y * 4);
        // ---- arms (2D hand target -> 3D two-bone IK) ----
        ArmIK(r, _armR, CompanionMotion.HandAt(CompanionMotion.ShoulderLeft, p.ShoulderL, p.ElbowL), CompanionMotion.ShoulderLeft);
        ArmIK(r, _armL, CompanionMotion.HandAt(CompanionMotion.ShoulderRight, p.ShoulderR, p.ElbowR), CompanionMotion.ShoulderRight);
        Fingers(r, "right", p.HandL);
        Fingers(r, "left", p.HandR);
        // ---- face ----
        Face(r, p, blink);
        return r;
    }

    private static float Deg(double d) => (float)(d * Math.PI / 180);

    private void ArmIK(AvatarRigPose r, Arm a, Pt hand2D, Pt shoulder2D)
    {
        var dx = (float)(hand2D.X - shoulder2D.X) * _scaleX; var dy = (float)(hand2D.Y - shoulder2D.Y) * _scale;
        var inward = Math.Max(0, -dx * a.Out);                                // how far the hand crosses toward the middle
        var high = Math.Clamp((-dy + (a.Upper + a.Lower) * 0.55f) / ((a.Upper + a.Lower) * 0.6f), 0, 1); // hand above the waist
        var z = 0.035f + inward * 1.1f + high * 0.16f;
        var target = a.Shoulder + new Vector3(dx, -dy, z);
        if (target.X * a.Out < 0.03f) target.X = 0.03f * a.Out;           // hands meet in the middle; they never cross
        var restOut = Math.Abs(a.Shoulder.X) + 0.075f;                      // a hanging hand stays clear of the hips and clothes
        if (dy > (a.Upper + a.Lower) * 0.6f && inward < 0.06f)
        {
            if (Math.Abs(target.X) < restOut) target.X = restOut * a.Out;
            // hanging hands rest relaxed just in front of the clothes (bent a little), never behind or inside them
            target.Z = Math.Max(target.Z, a.Shoulder.Z + 0.11f);
            target.Y = Math.Max(target.Y, a.Shoulder.Y - (a.Upper + a.Lower) * 0.9f);
        }
        var reach = a.Upper + a.Lower - 0.002f;
        var d = target - a.Shoulder; var len = d.Length();
        if (len > reach) { target = a.Shoulder + d / len * reach; len = reach; }
        len = Math.Max(len, Math.Abs(a.Upper - a.Lower) + 0.01f);
        var dir = Vector3.Normalize(target - a.Shoulder);
        var pole = new Vector3(a.Out * 0.45f, -1f, -0.25f);                 // elbows point down, out and a little back
        var perp = pole - dir * Vector3.Dot(pole, dir);
        perp = perp.LengthSquared() < 1e-8f ? new Vector3(0, -1, 0) : Vector3.Normalize(perp);
        var cosA = Math.Clamp((a.Upper * a.Upper + len * len - a.Lower * a.Lower) / (2 * a.Upper * len), -1, 1);
        var elbow = a.Shoulder + dir * a.Upper * cosA + perp * a.Upper * MathF.Sqrt(1 - cosA * cosA);
        var restUpper = Vector3.Normalize(a.Elbow - a.Shoulder); var restLower = Vector3.Normalize(a.Hand - a.Elbow);
        var qUpper = AvatarPoser.FromTo(restUpper, Vector3.Normalize(elbow - a.Shoulder));
        var lowerWorld = AvatarPoser.FromTo(Vector3.Transform(restLower, qUpper), Vector3.Normalize(target - elbow)) * qUpper;
        r.Rotate(a.Side + "UpperArm", qUpper);
        r.Rotate(a.Side + "LowerArm", Quaternion.Inverse(qUpper) * lowerWorld);
    }

    private void Fingers(AvatarRigPose r, string side, HandShape shape)
    {
        // curl toward the palm: in the T-pose the palms face down and fingers point along ±X
        var sign = side == "left" ? -1f : 1f;
        Quaternion Curl(float deg) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, sign * Deg(deg));
        var (index, middle, ring, little, thumb) = shape switch
        {
            HandShape.Open => (4f, 4f, 6f, 8f, 0f),
            HandShape.Fist => (82f, 86f, 88f, 88f, 40f),
            HandShape.Thumb => (84f, 88f, 88f, 88f, -10f),
            HandShape.Point => (2f, 80f, 86f, 88f, 35f),
            _ => (18f, 24f, 28f, 32f, 12f),                                   // relaxed
        };
        foreach (var (f, deg) in new[] { ("Index", index), ("Middle", middle), ("Ring", ring), ("Little", little) })
        {
            r.Rotate($"{side}{f}Proximal", Curl(deg * 0.85f));
            r.Rotate($"{side}{f}Intermediate", Curl(deg * 1.0f));
            r.Rotate($"{side}{f}Distal", Curl(deg * 0.7f));
        }
        // thumb folds across the palm around the forward axis
        var tq = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -sign * Deg(thumb));
        r.Rotate($"{side}ThumbProximal", tq);
        r.Rotate($"{side}ThumbDistal", Quaternion.CreateFromAxisAngle(Vector3.UnitY, -sign * Deg(thumb * 0.8f)));
        if (shape == HandShape.Thumb) r.Rotate($"{side}Hand", Quaternion.CreateFromAxisAngle(Vector3.UnitX, Deg(-20)));
    }

    private void Face(AvatarRigPose r, CompanionPose p, float blink)
    {
        var smile = (float)p.Smile;
        if (p.HappyEyes) r.Express("happy", 0.85f);
        else if (smile > 0.15f) r.Express("happy", Math.Clamp((smile - 0.15f) * 0.45f, 0, 0.55f));
        if (smile < -0.1f) r.Express("sad", Math.Clamp(-smile * 0.8f, 0, 0.8f));
        if (p.Mood == Mood.Sad || p.BrowTiltL > 4) r.Express("sad", 0.35f);
        if (p.BrowL < -3.5 && p.BrowR < -3.5 && !p.HappyEyes) r.Express("surprised", 0.25f);
        if (p.Mood == Mood.Surprised) r.Express("surprised", 0.45f);
        if (p.Mood == Mood.Love) r.Express("relaxed", 0.3f);
        // eyelids: CompanionPose.Lid (sleepy) and the window's blink
        var closed = Math.Clamp(Math.Max(1 - (float)p.Lid, blink), 0, 1);
        if (!p.HappyEyes) r.Express("blink", closed);
        // a wink closes one eye with the model's own blinkLeft/blinkRight; a model without them gets a smiling squint instead
        // (never a fake one-eyed blink built from the two-eyed shape)
        foreach (var (amount, shape) in new[] { ((float)p.WinkL, "blinkLeft"), ((float)p.WinkR, "blinkRight") })
        {
            if (amount <= 0.01f) continue;
            if (_m.Expressions.ContainsKey(shape)) r.Express(shape, Math.Clamp(amount, 0, 1));
            else r.Express("happy", Math.Clamp(amount * 0.5f, 0, 0.5f));
        }
        // mouth from the viseme chosen from the real audio
        var open = (float)Math.Clamp(p.MouthOpen, 0, 1);
        switch (p.Mouth)
        {
            case Viseme.A: r.Express("aa", 0.25f + open * 0.75f); break;
            case Viseme.E: r.Express("ee", 0.3f + open * 0.6f); r.Express("ih", open * 0.2f); break;
            case Viseme.O: r.Express("oh", 0.3f + open * 0.7f); break;
            case Viseme.F: r.Express("ih", 0.25f + open * 0.3f); break;
            case Viseme.M: break;                                              // lips together
            case Viseme.Big: r.Express("aa", 0.75f); r.Express("happy", 0.4f); break;
            case Viseme.Laugh: r.Express("aa", 0.55f + open * 0.4f); r.Express("happy", 0.6f); break;
            case Viseme.Yawn: r.Express("oh", 0.9f); break;
            case Viseme.Sad: r.Express("sad", 0.3f); break;
            case Viseme.Smile: r.Express("happy", 0.15f); break;
        }
    }
}
