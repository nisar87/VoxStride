using System.Text.Json.Nodes;
using VoxStride.Core.Creative;
using VoxStride.Core.Tools;
using VoxStride.Tests.Intelligence;
using VoxStride.Tests.Intelligence.U11A;
using Xunit;

namespace VoxStride.Tests.Reliability;

/// <summary>
/// §9 (Windows CI Paint run, 2026-12-04): ctrl+s and Enter in a Save dialog can't be read back, so the run never counted
/// as done although the saved picture was confirmed from its own bytes. Such unconfirmed input steps now count as
/// confirmed only when a LATER files_check_saved confirmed the file and the assignment is finished; otherwise not.
/// </summary>
public sealed class SavedFileCoversInputStepsTests
{
    private static JsonObject J(params (string K, JsonNode? V)[] kv) { var o = new JsonObject(); foreach (var (k, v) in kv) o[k] = v; return o; }

    private static byte[] Drawing()
    {
        var img = new RgbaImage(40, 30);
        Array.Fill(img.Pixels, (byte)255);
        for (var x = 5; x < 35; x++) { var i = (15 * 40 + x) * 4; img.Pixels[i] = img.Pixels[i + 1] = img.Pixels[i + 2] = 0; }
        return Png.Encode(img);
    }

    private static async Task<TurnOutcome> Run(bool appSaves, bool modelChecks)
    {
        await using var rig = new TypedRig();
        rig.Registry.Add(new SavedFileCheckTool(rig.Scope));
        var target = Path.Combine(rig.Folders.Path(VoxStride.Core.Files.KnownFolder.Desktop), "house.png");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var paint = rig.Desktop.Add("mspaint", "Untitled - Paint", 0x51, new FakeDesktop.Ctl("pane", "Canvas"));
        rig.Desktop.OnKeys = (w, _, k) => { if (appSaves && k.Ctrl && k.Key == "s") File.WriteAllBytes(target, Drawing()); };
        rig.Model.On(_ => true, t => t.Round switch
        {
            0 => new CallTools("ui_press_keys", J(("windowId", paint.Id), ("shortcut", "ctrl+s"))),
            1 when modelChecks => new CallTools(SavedFileCheckTool.Name, J(("path", target), ("format", "png"))),
            _ => new Reply("Saved your drawing as house.png."),
        });
        return await rig.TypeAsync("save the drawing in Paint as a PNG file");
    }

    [Fact]
    public async Task AConfirmedSavedFileConfirmsTheKeyPressThatMadeIt() =>
        Assert.True((await Run(appSaves: true, modelChecks: true)).ClaimedSuccess);

    [Fact]
    public async Task WithoutTheFileCheckTheKeyPressStaysUnconfirmed() =>
        Assert.False((await Run(appSaves: true, modelChecks: false)).ClaimedSuccess);

    [Fact]
    public async Task WhenNothingWasSavedTheRunIsNotASuccess()
    {
        var r = await Run(appSaves: false, modelChecks: true);
        Assert.False(r.ClaimedSuccess);
        Assert.Contains("no file", r.Reply, StringComparison.OrdinalIgnoreCase);
    }
}
