namespace VoxStride.Core.Artistic;

/// <summary>
/// Decides whether a new 2.5D frame would look any different from the one on screen. The evaluated pose is compared with
/// the last drawn one: if no vertex moved by at least <see cref="MinPixels"/> display pixels and no part's opacity changed
/// by at least <see cref="MinOpacity"/>, drawing again would only burn CPU/GPU. Exact (it looks at the real geometry, not
/// at parameter names), cheap (a few thousand floats), and never holds back a blink, a saccade or speech: those move
/// pixels, so they always draw.
/// </summary>
public sealed class ArtisticFrameGate
{
    public const float MinPixels = 0.35f, MinOpacity = 0.01f;
    /// <summary>Even when nothing moves, redraw at least this often (cheap safety net).</summary>
    public const double MaxIdleSeconds = 2.0;

    private float[][]? _pos;
    private float[]? _op;
    private int _w, _h;
    private double _last = double.NegativeInfinity;
    public long Drawn { get; private set; }
    public long Skipped { get; private set; }

    /// <param name="scale">Canvas-to-display scale used for drawing.</param>
    public bool ShouldRender(ArtisticPose pose, int width, int height, float scale, double now)
    {
        var draw = _pos is null || width != _w || height != _h || now - _last >= MaxIdleSeconds || Changed(pose, scale);
        if (!draw) { Skipped++; return false; }
        Remember(pose); _w = width; _h = height; _last = now; Drawn++;
        return true;
    }

    /// <summary>Forget the last frame (device reset, bitmap recreated): the next call draws.</summary>
    public void Invalidate() => _pos = null;

    private bool Changed(ArtisticPose pose, float scale)
    {
        var limit = MinPixels / Math.Max(1e-4f, scale);
        var limitSq = limit * limit;
        for (var p = 0; p < pose.Opacity.Length; p++)
        {
            var o = pose.Opacity[p];
            if (MathF.Abs(o - _op![p]) >= MinOpacity) return true;
            if (o <= 0 && _op[p] <= 0) continue;               // invisible parts can move freely
            var a = pose.Positions[p]; var b = _pos![p];
            for (var i = 0; i < a.Length; i += 2)
            {
                var dx = a[i] - b[i]; var dy = a[i + 1] - b[i + 1];
                if (dx * dx + dy * dy >= limitSq) return true;
            }
        }
        return false;
    }

    private void Remember(ArtisticPose pose)
    {
        if (_pos is null || _pos.Length != pose.Positions.Length)
        {
            _pos = new float[pose.Positions.Length][];
            for (var p = 0; p < _pos.Length; p++) _pos[p] = new float[pose.Positions[p].Length];
            _op = new float[pose.Opacity.Length];
        }
        for (var p = 0; p < _pos.Length; p++) Array.Copy(pose.Positions[p], _pos[p], _pos[p].Length);
        Array.Copy(pose.Opacity, _op!, _op!.Length);
    }
}
