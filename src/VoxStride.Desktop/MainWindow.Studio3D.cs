using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VoxStride.Contracts;
using VoxStride.Core.Avatar;

namespace VoxStride.Desktop;

/// <summary>Companion Studio, 3D: a real-time preview (drag to turn, wheel to zoom), colour customisation
/// (with an optional photo palette that never leaves the PC) and validated import of the user's own VRM avatar.</summary>
public partial class MainWindow
{
    private CinematicCharacter? _stage3D;
    private Point? _dragFrom;
    private static readonly string[] Swatches = ["#7B4CE8", "#B48CFF", "#2B1A4A", "#C9C9DB", "#F2EFE8", "#3A2A24", "#B7652F", "#E8C27A", "#2F6FD8", "#2FA88A", "#D84C6A", "#1C1C22"];

    private void StudioView3D_Changed(object sender, RoutedEventArgs e)
    {
        if (StudioView3D.IsChecked == true) Show3DStage(); else Hide3DStage(restoreClassic: true);
    }

    private void Show3DStage()
    {
        Hide3DStage(restoreClassic: false);
        var s = _app.Settings; var id = (_studioSelected ?? CompanionCharacters.Get(s.CompanionCharacter)).Id;
        var path = CinematicCharacter.ResolveModel(s, id);
        if (path is null) { Studio3DInfo.Text = "No 3D model for this character yet."; StudioView3D.IsChecked = false; return; }
        _stage3D = CinematicCharacter.TryCreateFrom(path, path, out var error);
        if (_stage3D is null) { Studio3DInfo.Text = error; StudioView3D.IsChecked = false; return; }
        _stage3D.ApplyTints(s);
        StudioStage.Content = _stage3D.View;
        Studio3DInfo.Text = $"{(_stage3D.Info.Software ? "Software rendering (no graphics card)" : _stage3D.Info.Adapter)}. Drag to turn, wheel to zoom.";
        _stageTimer?.Start();
    }

    /// <summary>Frees the 3D preview (leaving the Studio, closing the window or switching back to the drawn character).</summary>
    private void Hide3DStage(bool restoreClassic)
    {
        if (_stage3D is null) return;
        if (StudioStage.Content == _stage3D.View) StudioStage.Content = restoreClassic ? _stageRig?.Visual : null;
        _stage3D.Dispose(); _stage3D = null;
    }

    /// <summary>Called from the Studio's animation tick: draws the 3D preview with the same demo motion as the 2D stage.</summary>
    private void Render3DStage(VoxStride.Core.Live.CompanionPose pose, double t, double blink)
    {
        if (_stage3D is null) return;
        var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        try { _stage3D.Render(pose, t, (float)blink, 1 / 30f, (int)(300 * scale), (int)(375 * scale)); }
        catch (Exception ex) { Log.Warn("studio", "3D preview failed", ex); Studio3DInfo.Text = "The 3D preview stopped: " + ex.Message; StudioView3D.IsChecked = false; }
    }

    private void StudioStage_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_stage3D is null) return;
        _dragFrom = e.GetPosition(StudioStageBox); StudioStageBox.CaptureMouse();
    }

    private void StudioStage_MouseMove(object sender, MouseEventArgs e)
    {
        if (_stage3D is null || _dragFrom is not { } from || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(StudioStageBox);
        _stage3D.Yaw = (float)((_stage3D.Yaw + (p.X - from.X) * 0.6) % 360);
        _dragFrom = p;
    }

    private void StudioStage_MouseUp(object sender, MouseButtonEventArgs e) { _dragFrom = null; StudioStageBox.ReleaseMouseCapture(); }

    private void StudioStage_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (_stage3D is null) return;
        _stage3D.Zoom = (float)Math.Clamp(_stage3D.Zoom * (e.Delta > 0 ? 1.1 : 1 / 1.1), 0.7, 2.6);
        e.Handled = true;
    }

    // ---------- colours ----------

    private void BuildSwatches()
    {
        if (TintSwatches.Children.Count > 0) return;
        foreach (var hex in Swatches) TintSwatches.Children.Add(SwatchButton(hex));
    }

    private Button SwatchButton(string hex)
    {
        var b = new Button
        {
            Width = 26, Height = 26, Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, ToolTip = hex,
            Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)), BorderThickness = new Thickness(1),
        };
        b.SetResourceReference(BorderBrushProperty, "Vx.Border");
        System.Windows.Automation.AutomationProperties.SetName(b, $"Colour {hex}");
        b.Click += (_, _) => SetTint(hex);
        return b;
    }

    private void SetTint(string? hex)
    {
        var s = _app.Settings;
        if (TintHair.IsChecked == true) s.HairTint = hex;
        else if (TintEyes.IsChecked == true) s.EyeTint = hex;
        else s.OutfitTint = hex;
        s.Save();
        _stage3D?.ApplyTints(s);
        _app.ApplyCompanionLook();
    }

    private void TintReset_Click(object sender, RoutedEventArgs e)
    {
        var s = _app.Settings; s.HairTint = s.EyeTint = s.OutfitTint = null; s.Save();
        _stage3D?.ApplyTints(s); _app.ApplyCompanionLook();
    }

    /// <summary>Six dominant colours of a photo (decoded locally, never stored or sent anywhere).</summary>
    private void TintFromPhoto_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a photo to take colours from (it stays on your PC)", Filter = "Pictures (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var hexes = DominantColours(dlg.FileName, 6);
            PhotoSwatches.Children.Clear();
            foreach (var h in hexes) PhotoSwatches.Children.Add(SwatchButton(h));
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or FileFormatException)
        {
            MessageBox.Show("That picture couldn't be read.", "VoxStride");
        }
    }

    public static IReadOnlyList<string> DominantColours(string path, int count)
    {
        var img = new BitmapImage();
        img.BeginInit(); img.CacheOption = BitmapCacheOption.OnLoad; img.UriSource = new Uri(path); img.DecodePixelWidth = 96; img.EndInit();
        var bmp = new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
        var px = new byte[bmp.PixelWidth * bmp.PixelHeight * 4]; bmp.CopyPixels(px, bmp.PixelWidth * 4, 0);
        var pts = new List<(double R, double G, double B)>();
        for (var i = 0; i < px.Length; i += 4) pts.Add((px[i + 2], px[i + 1], px[i]));
        return KMeans(pts, count).Select(c => $"#{(int)c.R:X2}{(int)c.G:X2}{(int)c.B:X2}").ToList();
    }

    public static List<(double R, double G, double B)> KMeans(List<(double R, double G, double B)> pts, int k)
    {
        var centres = Enumerable.Range(0, k).Select(i => pts[i * pts.Count / k]).ToList();
        for (var iter = 0; iter < 12; iter++)
        {
            var sums = new (double R, double G, double B, int N)[k];
            foreach (var p in pts)
            {
                var best = 0; var bd = double.MaxValue;
                for (var c = 0; c < k; c++) { var d = Math.Pow(p.R - centres[c].R, 2) + Math.Pow(p.G - centres[c].G, 2) + Math.Pow(p.B - centres[c].B, 2); if (d < bd) { bd = d; best = c; } }
                sums[best] = (sums[best].R + p.R, sums[best].G + p.G, sums[best].B + p.B, sums[best].N + 1);
            }
            for (var c = 0; c < k; c++) if (sums[c].N > 0) centres[c] = (sums[c].R / sums[c].N, sums[c].G / sums[c].N, sums[c].B / sums[c].N);
        }
        return centres;
    }

    // ---------- import ----------

    private async void ImportModel_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a 3D avatar (VRM 1.0)", Filter = "VRM avatars (*.vrm;*.glb)|*.vrm;*.glb" };
        if (dlg.ShowDialog() != true) return;
        ModelReport.Text = "Checking the model…";
        var (model, error) = await Task.Run(() =>
        {
            try
            {
                var info = new FileInfo(dlg.FileName);
                if (info.Length > AvatarLimits.Default.MaxFileBytes) return ((AvatarModel?)null, $"The file is too large ({info.Length / 1048576} MB).");
                return (AvatarModel.Load(File.ReadAllBytes(dlg.FileName)), (string?)null);
            }
            catch (AvatarFormatException ex) { return (null, ex.Message); }
            catch (IOException ex) { return (null, "The file couldn't be read: " + ex.Message); }
        });
        if (model is null) { ModelReport.Text = "Not imported. " + error; return; }
        var m = model.Meta;
        var licence = $"Author: {string.Join(", ", m.Authors.DefaultIfEmpty("unknown"))}. Licence: {m.LicenseUrl ?? "not stated"}; redistribution {(m.AllowRedistribution ? "allowed" : "not allowed")}; modification: {m.Modification}; commercial use: {m.CommercialUsage}.";
        var check = $"{m.Name}: {model.TriangleCount:N0} triangles, {model.Nodes.Length} bones and nodes, {model.Expressions.Count} expressions{(model.Expressions.ContainsKey("aa") ? " (lip sync)" : " (no mouth shapes: no lip sync)")}, {model.Springs.Length} hair/cloth chains.";
        var warn = model.Warnings.Count > 0 ? " Notes: " + string.Join(" ", model.Warnings.Take(3)) : "";
        if (MessageBox.Show($"{check}\n\n{licence}\n\nUse this avatar only if you have the right to (it's yours, or its licence allows it). Import it?", "VoxStride", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
        { ModelReport.Text = "Not imported."; return; }
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoxStride", "Characters3D");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, "custom.vrm");
        File.Copy(dlg.FileName, target, overwrite: true);
        var s = _app.Settings; s.CustomModelPath = target; s.CustomModelName = m.Name;
        if (s.CharacterMode == "classic") s.CharacterMode = "cinematic";
        s.Save();
        Log.Info("studio", $"custom 3D avatar imported ({model.TriangleCount} triangles)");
        ModelReport.Text = $"Imported. {check}{warn}";
        _app.ApplyCompanionLook();
        if (StudioView3D.IsChecked == true) Show3DStage(); else StudioView3D.IsChecked = true;
        LoadStudioSettings();
    }

    private void RemoveModel_Click(object sender, RoutedEventArgs e)
    {
        var s = _app.Settings;
        if (s.CustomModelPath is { } p) { Hide3DStage(restoreClassic: true); try { File.Delete(p); } catch (IOException) { } }
        s.CustomModelPath = null; s.CustomModelName = null; s.Save();
        ModelReport.Text = "Removed. The built-in 3D character is back.";
        _app.ApplyCompanionLook();
        if (StudioView3D.IsChecked == true) Show3DStage();
    }
}
