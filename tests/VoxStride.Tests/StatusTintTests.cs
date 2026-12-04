using System;
using System.IO;
using System.Linq;
using VoxStride.Core.Avatar;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Mic-muted status colour: only the luminous parts (digital face, light accents) turn red; base colours (skin,
/// cloth) never change, and amount 0 restores the original colours.</summary>
public sealed class StatusTintTests
{
    private static string Repo()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "VoxStride.sln"))) dir = Path.GetDirectoryName(dir)!;
        return dir;
    }

    [Fact]
    public void Muted_tint_reddens_only_the_glowing_eyes_and_clears_fully()
    {
        var model = AvatarModel.Load(File.ReadAllBytes(Path.Combine(Repo(), "art", "characters3d", "nova-celestia", "source", "Nova_Celestia.vrm")));
        var poser = new AvatarPoser(model);
        Assert.True(poser.HasLuminousParts);
        poser.Update(new AvatarRigPose(), 1 / 30f);
        var before = poser.MaterialStates.ToArray();
        poser.EmissiveTintAmount = 1; poser.Update(new AvatarRigPose(), 1 / 30f);
        var lit = 0;
        for (var i = 0; i < before.Length; i++)
        {
            var e = poser.MaterialStates[i].Emissive;
            // owner 2026-12-04: muted = red eyes only; every other glowing part keeps its colour
            var glows = model.EyeMaterials.Contains(i) && Math.Max(before[i].Emissive.X, Math.Max(before[i].Emissive.Y, before[i].Emissive.Z)) > 0.05f;
            if (!glows) Assert.Equal(before[i].Emissive, e);
            if (!glows || !model.Materials[i].Unlit) Assert.Equal(before[i].BaseColor, poser.MaterialStates[i].BaseColor);   // lit surfaces never change
            if (glows) { lit++; Assert.True(e.X > e.Y * 3 && e.X > e.Z * 3, $"material {i} not red: {e}"); }
            if (glows && model.Materials[i].Unlit) { var b = poser.MaterialStates[i].BaseColor; Assert.True(b.X >= b.Y * 3 && b.X >= b.Z * 3, $"display {i} not red: {b}"); }
        }
        Assert.True(lit > 0);
        poser.EmissiveTintAmount = 0; poser.Update(new AvatarRigPose(), 1 / 30f);
        for (var i = 0; i < before.Length; i++) { Assert.Equal(before[i].Emissive, poser.MaterialStates[i].Emissive); Assert.Equal(before[i].BaseColor, poser.MaterialStates[i].BaseColor); }
    }
}
