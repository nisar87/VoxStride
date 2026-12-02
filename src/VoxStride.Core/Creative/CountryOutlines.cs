using System.Globalization;
using System.IO.Compression;

namespace VoxStride.Core.Creative;

/// <summary>A country (Kind C) or a disputed/breakaway area (Kind D) from the bundled Natural Earth 1:50m outlines.</summary>
public sealed record Outline(char Kind, string Code, string Name, IReadOnlyList<string> AltNames, (double Lon, double Lat)? LabelPoint, string Note,
    IReadOnlyList<(double Lon, double Lat)[]> Rings, double West, double East, double South, double North)
{
    public bool Intersects(double w, double e, double s, double n) => West <= e && East >= w && South <= n && North >= s;

    /// <summary>Even-odd point-in-polygon over the outer rings.</summary>
    public bool Contains(double lat, double lon)
    {
        if (lon < West || lon > East || lat < South || lat > North) return false;
        var inside = false;
        foreach (var r in Rings)
            for (int i = 0, j = r.Length - 1; i < r.Length; j = i++)
                if ((r[i].Lat > lat) != (r[j].Lat > lat) && lon < (r[j].Lon - r[i].Lon) * (lat - r[i].Lat) / (r[j].Lat - r[i].Lat) + r[i].Lon) inside = !inside;
        return inside;
    }
}

/// <summary>
/// Country outlines for maps (owner report 2026-12-02: "a Pakistan map" was dots on an empty grid). Natural Earth 1:50m
/// admin-0 countries and its breakaway/disputed areas, public domain, simplified to 0.02° (tools/MapData). Natural Earth
/// draws de facto lines; VoxStride shades every disputed area in view and says so on the map, so the picture never
/// claims to settle a dispute. Loaded on first use only (startup never reads it).
/// </summary>
public static class CountryOutlines
{
    public const string Source = "Natural Earth 1:50m admin-0 countries and disputed areas (public domain), de facto lines, simplified";
    private static readonly Lazy<IReadOnlyList<Outline>> _all = new(Load);
    public static IReadOnlyList<Outline> All => _all.Value;

    /// <summary>Finds a country by ISO-3 code (PAK) or English name (Pakistan, Islamic Republic of Pakistan), case-insensitive.</summary>
    public static Outline? Find(string nameOrCode)
    {
        var q = nameOrCode.Trim();
        if (q.Length == 0) return null;
        var countries = All.Where(o => o.Kind == 'C').ToList();
        return countries.FirstOrDefault(o => o.Code.Equals(q, StringComparison.OrdinalIgnoreCase))
            ?? countries.FirstOrDefault(o => o.Name.Equals(q, StringComparison.OrdinalIgnoreCase))
            ?? countries.FirstOrDefault(o => o.AltNames.Any(a => a.Equals(q, StringComparison.OrdinalIgnoreCase)));
    }

    internal static IReadOnlyList<Outline> Load()
    {
        using var s = typeof(CountryOutlines).Assembly.GetManifestResourceStream("VoxStride.Core.Creative.Data.outlines-ne50m.txt.gz")
            ?? throw new InvalidOperationException("The bundled country outlines are missing.");
        using var gz = new GZipStream(s, CompressionMode.Decompress);
        using var rd = new StreamReader(gz, System.Text.Encoding.UTF8);
        var list = new List<Outline>();
        while (rd.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var f = line.Split('\t');
            if (f.Length != 7) throw new InvalidDataException("Bad outline record.");
            var rings = new List<(double, double)[]>();
            double w = 180, e = -180, so = 90, no = -90;
            foreach (var ringText in f[6].Split(';'))
            {
                var parts = ringText.Split(' ');
                var ring = new (double Lon, double Lat)[parts.Length];
                long x = 0, y = 0;
                for (var i = 0; i < parts.Length; i++)
                {
                    var c = parts[i].IndexOf(',');
                    x += long.Parse(parts[i].AsSpan(0, c), CultureInfo.InvariantCulture); y += long.Parse(parts[i].AsSpan(c + 1), CultureInfo.InvariantCulture);
                    ring[i] = (x / 100.0, y / 100.0);
                    w = Math.Min(w, ring[i].Lon); e = Math.Max(e, ring[i].Lon); so = Math.Min(so, ring[i].Lat); no = Math.Max(no, ring[i].Lat);
                }
                rings.Add(ring);
            }
            (double, double)? label = null;
            if (f[4].Split(',') is [var lx, var ly]) label = (double.Parse(lx, CultureInfo.InvariantCulture), double.Parse(ly, CultureInfo.InvariantCulture));
            list.Add(new Outline(f[0][0], f[1], f[2], f[3].Length == 0 ? [] : f[3].Split(';'), label, f[5], rings, w, e, so, no));
        }
        return list;
    }
}
