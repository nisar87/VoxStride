using System.Collections.Concurrent;
using VoxStride.Core.Creative;

namespace VoxStride.Core.Tools;

/// <summary>
/// Look-and-fix for the drawing tools (owner request 2026-12-04): the pictures VoxStride itself drew in this app
/// session, so the model may look at one and redraw it in place. A revision is allowed only for a file this app wrote,
/// still byte-for-byte what was written (the user hasn't changed or replaced it), within 30 minutes, at most
/// <see cref="MaxRevisions"/> times. Any other file is never overwritten.
/// </summary>
public static class DrawnPictures
{
    public const int MaxRevisions = 2;
    /// <summary>The longer side of the picture the model looks at (keeps each look to one small image).</summary>
    public const int PreviewSide = 640;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    private sealed record Entry(string Sha256, int Revisions, DateTimeOffset At);
    private static readonly ConcurrentDictionary<string, Entry> Made = new(StringComparer.OrdinalIgnoreCase);

    internal static Func<DateTimeOffset> Now = () => DateTimeOffset.UtcNow;

    public static bool CanRevise(string path, out string error)
    {
        error = "";
        if (!Made.TryGetValue(path, out var e) || Now() - e.At > Window)
        {
            error = "I can only redraw a picture I made a moment ago; make a new picture instead (leave revise out).";
            return false;
        }
        if (e.Revisions >= MaxRevisions) { error = $"I've already redrawn this picture {MaxRevisions} times; tell the user what still looks off instead."; return false; }
        byte[] disk;
        try { disk = File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = "That picture isn't there any more, so nothing was replaced."; return false; }
        if (Developer.CodeWorkspace.Sha256(disk) != e.Sha256) { error = "That picture was changed since I made it, so I won't replace it; make a new one instead."; return false; }
        return true;
    }

    /// <summary>After a write: a new picture starts at 0 revisions; a redraw of our own picture counts one more.</summary>
    public static void Remember(string path, byte[] written)
    {
        var sha = Developer.CodeWorkspace.Sha256(written);
        foreach (var old in Made.Where(p => Now() - p.Value.At > Window).Select(p => p.Key).ToList()) Made.TryRemove(old, out _);
        Made.AddOrUpdate(path, _ => new Entry(sha, 0, Now()), (_, e) => new Entry(sha, e.Revisions + 1, Now()));
    }

    public static int RevisionsLeft(string path) => Made.TryGetValue(path, out var e) ? MaxRevisions - e.Revisions : 0;

    /// <summary>A small copy of the PNG for the model to look at, or null if it can't be made.</summary>
    public static string? Preview(byte[] png, CancellationToken ct)
    {
        try
        {
            var img = Png.Decode(png, ct);
            var scale = Math.Min(1.0, (double)PreviewSide / Math.Max(img.Width, img.Height));
            if (scale < 1)
            {
                int w = Math.Max(1, (int)Math.Round(img.Width * scale)), h = Math.Max(1, (int)Math.Round(img.Height * scale));
                img = ImageComposer.Compose(w, h, (255, 255, 255, 255), [new CompositionLayer("image", 0, 0, w, h, img, "stretch")], ct);
                png = Png.Encode(img);
            }
            var id = "drw-" + Guid.NewGuid().ToString("N")[..12];
            CapturedImages.Put(id, png, "image/png");
            return id;
        }
        catch (CreativeRejectedException) { return null; }
    }

    /// <summary>For tests.</summary>
    internal static void Clear() => Made.Clear();
}
