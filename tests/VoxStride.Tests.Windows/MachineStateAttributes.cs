using Xunit;

namespace VoxStride.Tests.Windows;

/// <summary>
/// Tests that change machine state (HKCU Uninstall registrations, %LOCALAPPDATA%\Programs, console windows, the Run box)
/// run only on a disposable CI runner (GITHUB_ACTIONS=true) or with an explicit opt-in (VOXSTRIDE_ALLOW_MACHINE_CHANGES=1).
/// Anywhere else (e.g. the owner's PC) they are reported as skipped with this reason: VoxStride never changes the owner's
/// Windows settings.
/// </summary>
public static class MachineState
{
    public const string OptIn = "VOXSTRIDE_ALLOW_MACHINE_CHANGES";
    public static string? SkipReason =>
        Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" || Environment.GetEnvironmentVariable(OptIn) == "1"
            ? null
            : $"changes machine state (registry/user Programs folder/console/Run box): runs only on a disposable CI runner (GITHUB_ACTIONS=true) or with {OptIn}=1";
}

public sealed class MachineStateFactAttribute : FactAttribute
{
    public MachineStateFactAttribute() { if (MachineState.SkipReason is { } r) Skip = r; }
}

public sealed class MachineStateTheoryAttribute : TheoryAttribute
{
    public MachineStateTheoryAttribute() { if (MachineState.SkipReason is { } r) Skip = r; }
}
