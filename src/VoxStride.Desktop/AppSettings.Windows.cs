namespace VoxStride.Desktop;

/// <summary>The parts of <see cref="AppSettings"/> that read Windows itself (kept out of the settings file format).</summary>
public sealed partial class AppSettings
{
    /// <summary>U10: reduced motion in effect: the user's choice, or Windows' "Show animations" turned off (read only;
    /// VoxStride never changes the Windows setting).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool EffectiveReducedMotion => VoxStride.Core.Ux.CompanionCues.ReduceMotion(ReducedMotion, System.Windows.SystemParameters.ClientAreaAnimation);
}
