namespace VoxStride.Core.Ux;

/// <summary>
/// Owner correction phase 2026-12-02, P6: the Cinematic 3D model is an experimental preview and visibly below the
/// approved character designs, so it must never be shown as the finished character. "Automatic" used to switch to it on
/// any capable graphics card; it now picks a 3D model only when that model is marked production quality (none is yet).
/// Choosing "Cinematic 3D (experimental)" yourself still shows it, clearly labelled.
/// </summary>
public static class CharacterModes
{
    /// <summary>No built-in 3D model has passed the visual-quality gate yet (docs/characters/CHARACTER_MODES_STATUS.md).</summary>
    public static bool ProductionReady3D(string characterId) => false;

    /// <summary>Null when the 3D character should be shown; otherwise why not ("" = the mode simply isn't 3D).</summary>
    public static string? Why3DNot(string? mode, string characterName, string? modelPath, bool productionReady) => mode switch
    {
        "cinematic" when modelPath is not null => null,
        "cinematic" => $"No 3D model for {characterName} yet; showing the Classic character.",
        "auto" when modelPath is not null && productionReady => null,
        "auto" => "Automatic shows the Classic character: the 3D character is still an experimental preview.",
        _ => "",
    };

    /// <summary>Shown wherever the experimental 3D character is on screen (status line, Appearance page).</summary>
    public const string Preview3DNotice = "Cinematic 3D is an experimental preview, not the finished character design. The approved artwork is in Classic and Premium illustrated.";
}
