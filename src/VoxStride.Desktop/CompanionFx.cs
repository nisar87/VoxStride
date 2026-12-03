using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VoxStride.Desktop;

/// <summary>Hearts float up, sparkles twinkle, a "?" bobs while asking. Drawn on three text blocks in a 240×300 design
/// box: the Classic character's own layer, or the Interactive 3D character's window (so they appear where it stands).</summary>
internal static class CompanionFx
{
    public const double Width = 240, Height = 300;

    /// <summary>The three text blocks of an effect layer (sizes as in the Classic layer).</summary>
    public static Canvas CreateLayer(out TextBlock[] blocks)
    {
        var canvas = new Canvas { Width = Width, Height = Height, IsHitTestVisible = false };
        blocks = [Block(22), Block(16), Block(19)];
        foreach (var b in blocks) canvas.Children.Add(b);
        return canvas;
        static TextBlock Block(double size) => new() { FontSize = size, Visibility = Visibility.Collapsed, FontFamily = new FontFamily("Segoe UI Symbol"), IsHitTestVisible = false };
    }

    public static void Apply(TextBlock[] all, string? fx, double k, double t)
    {
        if (fx is null) { foreach (var f in all) if (f.Visibility != Visibility.Collapsed) f.Visibility = Visibility.Collapsed; return; }
        (string Glyph, Color Colour, double X, double Y, double Delay)[] parts = fx switch
        {
            "hearts" => [("♥", Color.FromRgb(0xFF, 0x5C, 0x8A), 62, 196, 0), ("♥", Color.FromRgb(0xFF, 0x86, 0xA8), 176, 190, 0.18), ("♥", Color.FromRgb(0xFF, 0x3E, 0x6C), 120, 40, 0.34)],
            "sparkles" => [("✦", Color.FromRgb(0xFF, 0xD1, 0x4A), 40, 70, 0), ("✦", Color.FromRgb(0x9B, 0x8C, 0xFF), 196, 54, 0.2), ("✧", Color.FromRgb(0xFF, 0xE5, 0x8A), 206, 150, 0.4)],
            "question" => [("?", Color.FromRgb(0xF5, 0xB7, 0x3B), 186, 30, 0), ("", Colors.Transparent, 0, 0, 0), ("", Colors.Transparent, 0, 0, 0)],
            _ => [],
        };
        for (var i = 0; i < all.Length; i++)
        {
            var f = all[i];
            if (i >= parts.Length || parts[i].Glyph.Length == 0) { f.Visibility = Visibility.Collapsed; continue; }
            var (glyph, colour, x, y, delay) = parts[i];
            var q = Math.Clamp((k - delay) / (1 - delay), 0, 1);
            double dx = 0, dy = 0, opacity, size = 1;
            switch (fx)
            {
                case "hearts": dy = -60 * q; dx = 6 * Math.Sin(q * 9 + i); opacity = q is > 0 and < 1 ? Math.Sin(Math.PI * q) : 0; size = 0.8 + 0.4 * q; break;
                case "sparkles": opacity = q is > 0 and < 1 ? Math.Abs(Math.Sin(Math.PI * q * 2)) : 0; size = 0.7 + 0.6 * Math.Sin(Math.PI * q); break;
                default: dy = -4 * Math.Abs(Math.Sin(t * 3)); opacity = 1; break; // question mark bobs
            }
            if (f.Text != glyph) f.Text = glyph;
            if (f.Foreground is not SolidColorBrush b || b.Color != colour) f.Foreground = new SolidColorBrush(colour);
            Canvas.SetLeft(f, Math.Round(x + dx, 1)); Canvas.SetTop(f, Math.Round(y + dy, 1));
            f.Opacity = Math.Round(Math.Max(0, opacity), 2);
            var sz = Math.Round(size, 2);
            if (f.Tag is not double was || was != sz) { f.Tag = sz; f.RenderTransform = Math.Abs(sz - 1) < 0.02 ? Transform.Identity : new ScaleTransform(sz, sz); } // only when it changes
            f.Visibility = f.Opacity > 0.01 ? Visibility.Visible : Visibility.Hidden;
        }
    }
}
