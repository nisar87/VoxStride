using VoxStride.Core.Ux;
using Xunit;

namespace VoxStride.Tests;

/// <summary>Owner correction phase 2026-12-02, P6: the experimental 3D model is never presented as the finished character.</summary>
public sealed class CharacterModesTests
{
    [Fact]
    public void AutomaticNeverPicksAnExperimentalModel()
    {
        Assert.NotNull(CharacterModes.Why3DNot("auto", "Nova", "nova.vrm", productionReady: false));
        Assert.False(CharacterModes.ProductionReady3D("nova"));
    }

    [Fact]
    public void ChoosingCinematicYourselfStillShowsIt() => Assert.Null(CharacterModes.Why3DNot("cinematic", "Nova", "nova.vrm", productionReady: false));

    [Fact]
    public void AFinishedModelWouldBeAllowedInAutomatic() => Assert.Null(CharacterModes.Why3DNot("auto", "Nova", "nova.vrm", productionReady: true));

    [Fact]
    public void ClassicIsNot3D() => Assert.Equal("", CharacterModes.Why3DNot("classic", "Nova", "nova.vrm", productionReady: true));

    [Fact]
    public void TheNoticeSaysItIsNotTheFinalDesign() => Assert.Contains("not the finished character", CharacterModes.Preview3DNotice);
}
