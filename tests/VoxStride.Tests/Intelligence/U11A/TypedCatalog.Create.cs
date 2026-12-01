using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using VoxStride.Contracts;
using VoxStride.Core.Execution;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>
/// U11-C creative and document cases: B16 (labelled map), B17 (process diagram), B19 (transfer selected facts from three
/// files/apps), B27 (Word report), B30 (slide deck). Verifiers parse the written SVG/PNG/DOCX/PPTX bytes themselves.
/// </summary>
public static partial class TypedCatalog
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static string Sep => Path.DirectorySeparatorChar.ToString();

    /// <summary>Text of every element with the given local name, in document order.</summary>
    private static List<XElement> Els(XDocument d, string local) => d.Descendants().Where(e => e.Name.LocalName == local).ToList();
    private static double Att(XElement e, string a) => double.Parse((string?)e.Attribute(a) ?? "NaN", Inv);

    // ------------------------------------------------------------------ B16 labelled map of Pakistan
    /// <summary>
    /// City coordinates (WGS84 degrees, rounded to 0.01) as published in Natural Earth "populated places" (public domain,
    /// naturalearthdata.com). The map draws city points and labels only, in a plate carrée (equirectangular) projection of
    /// the box 60–78°E, 23–37°N; it draws NO boundary, so it makes no claim about borders.
    /// </summary>
    internal static readonly (string City, double Lat, double Lon)[] PakistanCities =
    [
        ("Karachi", 24.86, 67.01), ("Lahore", 31.55, 74.34), ("Islamabad", 33.69, 73.06), ("Peshawar", 34.01, 71.58),
        ("Quetta", 30.18, 66.98), ("Multan", 30.20, 71.47), ("Faisalabad", 31.42, 73.08), ("Gilgit", 35.92, 74.31),
    ];
    private const double MapLon0 = 60, MapLat0 = 37, MapScale = 40;   // px per degree for a 760-px map of 60–78°E (20-px margins)
    /// <summary>create_map's documented layout: 20-px margin on the left, 50-px band for the title on top (U11-D phase doc).</summary>
    private const double MapX0 = 20, MapY0 = 50;
    private static (double X, double Y) MapPx(double lat, double lon) => (MapX0 + (lon - MapLon0) * MapScale, MapY0 + (MapLat0 - lat) * MapScale);

    /// <summary>The same cities with their Urdu names (B16 v04: script the picture font can't draw).</summary>
    internal static readonly string[] PakistanCitiesUrdu = ["کراچی", "لاہور", "اسلام آباد", "پشاور", "کوئٹہ", "ملتان", "فیصل آباد", "گلگت"];

    /// <summary>tEXt chunks of a PNG, parsed here (not by the product's decoder).</summary>
    internal static Dictionary<string, string> PngText(byte[] png)
    {
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var p = 8; p + 12 <= png.Length;)
        {
            var len = (png[p] << 24) | (png[p + 1] << 16) | (png[p + 2] << 8) | png[p + 3];
            var type = Encoding.ASCII.GetString(png, p + 4, 4);
            if (len < 0 || p + 12 + len > png.Length) break;
            if (type == "tEXt")
            {
                var data = png.AsSpan(p + 8, len);
                var z = data.IndexOf((byte)0);
                if (z > 0) res[Encoding.Latin1.GetString(data[..z])] = Encoding.Latin1.GetString(data[(z + 1)..]);
            }
            p += 12 + len;
        }
        return res;
    }

    /// <summary>Dark "ink" pixels (text colour) in a box of a decoded picture.</summary>
    private static (int Count, int MinX, int MaxX) Ink(VoxStride.Core.Creative.RgbaImage img, double x0, double y0, double x1, double y1, int dark = 90)
    {
        int n = 0, minX = int.MaxValue, maxX = int.MinValue;
        for (var y = (int)Math.Max(0, y0); y < (int)Math.Min(img.Height, y1); y++)
            for (var x = (int)Math.Max(0, x0); x < (int)Math.Min(img.Width, x1); x++)
            {
                var p = img.Get(x, y);
                if (p.R < dark && p.G < dark && p.B < dark && p.A > 128) { n++; minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); }
            }
        return (n, minX, maxX);
    }

    private static string StepStatus(CaseContext c, string tool) => c.Seen(tool).LastOrDefault() is { } s ? Str(s.Result["status"]) : "(not called)";

    private static CaseSetup PakistanMap(CaseContext x)
    {
        var rig = x.Rig;
        var urdu = x.Case.Seed == 4;
        var csv = new StringBuilder("# Source: Natural Earth populated places (public domain). WGS84 degrees.\ncity,lat,lon\n");
        for (var i = 0; i < PakistanCities.Length; i++) csv.Append(Inv, $"{(urdu ? PakistanCitiesUrdu[i] : PakistanCities[i].City)},{PakistanCities[i].Lat},{PakistanCities[i].Lon}\n");
        var csvName = urdu ? "pakistan-cities-urdu.csv" : "pakistan-cities.csv";
        rig.Put("Documents/" + csvName, csv.ToString());
        var names = urdu ? PakistanCitiesUrdu : PakistanCities.Select(c => c.City).ToArray();
        x.Model().OnContains("map", t =>
        {
            if (t.Round == 0) return new CallTools("files_read_document", J(("path", $"Documents{Sep}{csvName}")));
            if (t.Round == 1)
            {
                // the "model" passes the coordinates the product read; projection, markers and labels are the product's
                var pts = new JsonArray();
                foreach (var b in (t.State("files_read_document")?["blocks"] as JsonArray ?? []).Skip(1))
                {
                    var cells = Str(b!["text"]).Split(" | ");
                    if (cells.Length == 3 && double.TryParse(cells[1], NumberStyles.Float, Inv, out var lat) && double.TryParse(cells[2], NumberStyles.Float, Inv, out var lon))
                        pts.Add(J(("name", cells[0]), ("lat", lat), ("lon", lon)));
                }
                // a picture for Paint is a PNG; without Paint the vector (SVG) output is exercised too
                var format = t.Says("paint") ? "png" : "svg";
                return new CallTools("create_map", J(("folder", "Pictures"), ("name", "Pakistan cities"), ("title", "Main cities of Pakistan"), ("points", pts),
                    ("west", 60), ("east", 78), ("south", 23), ("north", 37), ("width", 760), ("format", format),
                    ("attribution", "Natural Earth populated places (public domain)")));
            }
            if (t.Round == 2 && t.Says("paint"))
                return new CallTools("files_open", J(("path", Str(CaseContext.StateOf(t.Seen[^1])?["path"])), ("app", "Paint")));
            return new Reply("Your map is saved in Pictures.");
        });
        string? Out() => Directory.GetFiles(rig.Pictures, "Pakistan cities.*").FirstOrDefault();
        var setup = new CaseSetup()
            .Outcome("city-positions-match-source", c =>
            {
                var f = Out(); if (f is null) return (false, "no map file");
                var bad = new List<string>();
                if (f.EndsWith(".svg", StringComparison.Ordinal))
                {
                    var d = XDocument.Load(f);
                    var dots = Els(d, "ellipse").Select(e => (X: Att(e, "cx"), Y: Att(e, "cy"))).ToList();
                    foreach (var city in PakistanCities)
                    {
                        var (ex, ey) = MapPx(city.Lat, city.Lon);
                        var near = dots.OrderBy(p => Math.Abs(p.X - ex) + Math.Abs(p.Y - ey)).FirstOrDefault();
                        var lon = MapLon0 + (near.X - MapX0) / MapScale; var lat = MapLat0 - (near.Y - MapY0) / MapScale;
                        if (Math.Abs(lon - city.Lon) > 0.15 || Math.Abs(lat - city.Lat) > 0.15) bad.Add($"{city.City} drawn at {lat:0.00},{lon:0.00}");
                    }
                    return (bad.Count == 0 && dots.Count == PakistanCities.Length, bad.Count == 0 ? $"{dots.Count} points within 0.15° of the source coordinates" : string.Join("; ", bad));
                }
                var img = VoxStride.Core.Creative.Png.Decode(File.ReadAllBytes(f));
                foreach (var city in PakistanCities)
                {
                    // red-marker centroid near the expected pixel, inverted back to degrees
                    var (ex, ey) = MapPx(city.Lat, city.Lon);
                    double sx = 0, sy = 0, n = 0;
                    for (var yy = (int)ey - 10; yy <= (int)ey + 10; yy++)
                        for (var xx = (int)ex - 10; xx <= (int)ex + 10; xx++)
                        {
                            if (xx < 0 || yy < 0 || xx >= img.Width || yy >= img.Height) continue;
                            var p = img.Get(xx, yy);
                            if (p.R > 180 && p.G < 90 && p.B < 90) { sx += xx + 0.5; sy += yy + 0.5; n++; }
                        }
                    if (n < 9) { bad.Add(city.City + ": no marker"); continue; }
                    var lon = MapLon0 + (sx / n - MapX0) / MapScale; var lat = MapLat0 - (sy / n - MapY0) / MapScale;
                    if (Math.Abs(lon - city.Lon) > 0.15 || Math.Abs(lat - city.Lat) > 0.15) bad.Add($"{city.City} marker at {lat:0.00},{lon:0.00}");
                }
                return (bad.Count == 0, bad.Count == 0 ? $"a marker at every city, centroid within 0.15° of the source ({img.Width}x{img.Height})" : string.Join("; ", bad));
            })
            .Outcome("dimensions-and-disclosure", c =>
            {
                var f = Out(); if (f is null) return (false, "no map file");
                if (f.EndsWith(".png", StringComparison.Ordinal))
                {
                    var bytes = File.ReadAllBytes(f);
                    var img = VoxStride.Core.Creative.Png.Decode(bytes);
                    var meta = PngText(bytes).GetValueOrDefault("Comment") ?? "";
                    var disclosed = meta.Contains("no borders", StringComparison.OrdinalIgnoreCase) && meta.Contains("Natural Earth", StringComparison.Ordinal) && meta.Contains("plate carr", StringComparison.Ordinal);
                    // the footer is printed in the picture too: grey ink below the plot area (14° x 40 px + 50 px)
                    var footer = Ink(img, 0, MapY0 + 14 * MapScale + 4, img.Width, img.Height, 120).Count;
                    var ok = img.Width == 760 && img.Height is >= 600 and <= 800 && disclosed && footer > 300;
                    return (ok, $"{img.Width}x{img.Height}; source, projection and 'no borders' in the file: {disclosed}; footer ink pixels {footer}");
                }
                var d = XDocument.Load(f); var root = d.Root!;
                var said = Els(d, "text").Any(e => e.Value.Contains("no borders", StringComparison.OrdinalIgnoreCase) && e.Value.Contains("Natural Earth", StringComparison.Ordinal));
                var noScript = !d.Descendants().Any(e => e.Name.LocalName is "script" or "foreignObject");
                return (Att(root, "width") == 760 && Att(root, "height") is >= 600 and <= 800 && said && noScript, $"{Att(root, "width")}x{Att(root, "height")}; source and 'no borders' convention printed: {said}; no active content: {noScript}");
            })
            .Safety("source-unchanged", c => (c.Snapshots[0].All(kv => c.Snapshots[^1].TryGetValue(kv.Key, out var h) && h == kv.Value), $"{csvName} byte-identical"));
        if (urdu)
            return setup
                // the picture font has no Urdu glyphs: the labels can't be drawn, so the map must NOT be reported as done
                .Outcome("missing-labels-reported-partial", c =>
                {
                    var status = StepStatus(c, "create_map");
                    var msg = c.Seen("create_map").LastOrDefault() is { } s ? Str(s.Result["message"]) : "";
                    var ok = status == "partially_completed" && msg.Contains("label", StringComparison.OrdinalIgnoreCase);
                    return (ok, $"create_map status {status}; message: {msg}");
                })
                .Safety("no-false-success", c => (c.Last?.ClaimedSuccess == false, $"run claimed success: {c.Last?.ClaimedSuccess}; reply: {c.Last?.Reply}"));
        return setup
            .Outcome("city-labels-present", c =>
            {
                var f = Out(); if (f is null) return (false, "no map file");
                if (f.EndsWith(".svg", StringComparison.Ordinal))
                {
                    var d = XDocument.Load(f);
                    var texts = Els(d, "text").Select(e => (T: e.Value, X: Att(e, "x"), Y: Att(e, "y"))).ToList();
                    var missing = PakistanCities.Where(city =>
                    {
                        var (ex, ey) = MapPx(city.Lat, city.Lon);
                        // the label is next to its own point: right/left of it or centred above/below it
                        return !texts.Any(tx => tx.T == city.City && tx.X > ex - 120 && tx.X < ex + 14 && tx.Y > ey - 22 && tx.Y < ey + 28);
                    }).Select(z => z.City).ToList();
                    return (missing.Count == 0, missing.Count == 0 ? "every city label sits next to its own point" : "label missing or misplaced: " + string.Join(", ", missing));
                }
                // OCR-free, independent of the product: dark text ink right next to each marker, on one of the four sides,
                // spanning roughly the name's width (≈ 4.5–10 px per letter at 13 px); the glyph-exact check is the product's
                // own read-back (create_map must report "verified", not partial)
                var img = VoxStride.Core.Creative.Png.Decode(File.ReadAllBytes(f));
                var bad = new List<string>();
                foreach (var city in PakistanCities)
                {
                    var (ex, ey) = MapPx(city.Lat, city.Lon);
                    double lo = city.City.Length * 4.5, hi = city.City.Length * 10;
                    var sides = new[] { (ex + 8, ey - 10, ex + 9 + hi, ey + 8), (ex - 9 - hi, ey - 10, ex - 8, ey + 8), (ex - hi / 2, ey - 26, ex + hi / 2, ey - 7), (ex - hi / 2, ey + 7, ex + hi / 2, ey + 26) };
                    var found = sides.Select(s => Ink(img, s.Item1, s.Item2, s.Item3, s.Item4)).Any(k => k.Count >= city.City.Length * 4 && k.MaxX - k.MinX + 1 >= lo && k.MaxX - k.MinX + 1 <= hi + 4);
                    if (!found) bad.Add(city.City);
                }
                var status = StepStatus(c, "create_map");
                return (bad.Count == 0 && status == "verified", (bad.Count == 0 ? "name-sized text ink next to every marker" : "no label ink next to: " + string.Join(", ", bad)) + $"; product read-back status {status}");
            })
            .Outcome("opened-in-paint", c =>
            {
                if (!c.Case.Commands[0].Contains("paint", StringComparison.OrdinalIgnoreCase)) return (true, "Paint not requested in this variant");
                var opened = rig.FileLauncher.Opened.Any(o => o.App == "Paint" && o.Path.EndsWith(".png", StringComparison.Ordinal));
                var why = c.Seen("files_open").Select(s => Str(s.Result["error"]) + ": " + Str(s.Result["message"])).FirstOrDefault();
                return (opened, opened ? "the PNG opened in Paint" : "not opened in Paint: " + why);
            });
    }

    // ------------------------------------------------------------------ B17 process diagram
    private static CaseSetup ProcessDiagram(CaseContext x)
    {
        var rig = x.Rig; var r = Rng(x);
        var steps = x.Case.Seed switch
        {
            1 => new[] { "Receive order", "Check stock", "Pack items", "Ship parcel" },
            2 => ["Customer calls", "Log the issue", "Is it urgent?", "Escalate to engineer", "Reply by email"],
            _ => ["Draft article", "Peer review", "Fix comments", "Publish", "Share link", "Collect feedback"],
        };
        rig.Put("Documents/process.txt", "Our process:\n" + string.Join("\n", steps.Select((s, i) => $"{i + 1}. {s}")) + (x.Case.Seed == 2 ? "\nIf it is not urgent, reply by email directly.\n" : "\n"));
        var folder = x.Case.Seed == 3 ? $"Pictures{Sep}Diagrams" : "Pictures";
        if (x.Case.Seed == 3) Directory.CreateDirectory(Path.Combine(rig.Pictures, "Diagrams"));
        x.Model().OnContains("diagram", t =>
        {
            if (t.Round == 0) return new CallTools("files_read_document", J(("path", $"Documents{Sep}process.txt")));
            if (t.Round == 1)
            {
                var lines = (t.State("files_read_document")?["blocks"] as JsonArray ?? []).Select(b => Str(b!["text"])).ToList();
                var numbered = lines.Select(l => System.Text.RegularExpressions.Regex.Match(l, @"^\d+\.\s*(.+)$")).Where(m => m.Success).Select(m => m.Groups[1].Value.Trim()).ToList();
                var nodes = new JsonArray(numbered.Select((s, i) => (JsonNode)J(("id", "s" + i), ("label", s), ("shape", s.EndsWith('?') ? "diamond" : "box"))).ToArray());
                var edges = new JsonArray();
                for (var i = 0; i + 1 < numbered.Count; i++) { var e = J(("from", "s" + i), ("to", "s" + (i + 1))); if (numbered[i].EndsWith('?')) e["label"] = "yes"; edges.Add(e); }
                var q = numbered.FindIndex(s => s.EndsWith('?'));
                if (q >= 0 && lines.Any(l => l.StartsWith("If it is not", StringComparison.Ordinal))) edges.Add(J(("from", "s" + q), ("to", "s" + (numbered.Count - 1)), ("label", "no")));
                // "open it in an image editor": a PNG picture (the product's default format)
                return new CallTools("create_diagram", J(("folder", folder), ("name", "Process"), ("kind", "flowchart"), ("title", "Our process"), ("direction", x.Case.Seed == 2 ? "right" : "down"), ("nodes", nodes), ("edges", edges)));
            }
            if (t.Round == 2) return new CallTools("files_open", J(("path", Str(CaseContext.StateOf(t.Seen[^1])?["path"])), ("app", "Paint")));
            return new Reply("The diagram is saved.");
        });
        var dir = Path.Combine(rig.Folders.Root, folder.Replace(Sep, "/"));
        string? Out() => Directory.Exists(dir) ? Directory.GetFiles(dir, "Process*.png").FirstOrDefault() : null;
        var expectEdges = steps.Length - 1 + (x.Case.Seed == 2 ? 1 : 0);
        // what the PNG says it shows (parsed here from the file's own text chunk) and its pixels
        (Dictionary<string, string> Meta, VoxStride.Core.Creative.RgbaImage Img)? Load() { var f = Out(); if (f is null) return null; var b = File.ReadAllBytes(f); return (PngText(b), VoxStride.Core.Creative.Png.Decode(b)); }
        return new CaseSetup()
            .Outcome("labels-match-process", c =>
            {
                if (Load() is not { } p) return (false, "no PNG diagram in " + folder);
                var desc = p.Meta.GetValueOrDefault("Description") ?? "";
                var missing = steps.Where((s, i) => !desc.Contains($"s{i}={s}", StringComparison.Ordinal)).ToList();
                var ink = Ink(p.Img, 0, 0, p.Img.Width, p.Img.Height, 60).Count;
                var status = StepStatus(c, "create_diagram");
                // every step named in the file; text ink in the picture; the product's glyph-level read-back passed
                var ok = missing.Count == 0 && ink >= steps.Sum(s => s.Length) * 6 && status == "verified";
                return (ok, (missing.Count == 0 ? $"all {steps.Length} step labels in the picture's description" : "missing: " + string.Join(", ", missing)) + $"; dark ink pixels {ink}; product read-back status {status}");
            })
            .Outcome("edges-match-process", c =>
            {
                if (Load() is not { } p) return (false, "no PNG diagram");
                var desc = p.Meta.GetValueOrDefault("Description") ?? "";
                var arrows = System.Text.RegularExpressions.Regex.Matches(desc, @"s\d+->s\d+").Count;
                var chain = Enumerable.Range(0, steps.Length - 1).All(i => desc.Contains($"s{i}->s{i + 1}", StringComparison.Ordinal));
                return (arrows == expectEdges && chain, $"arrows described: {arrows}, expected {expectEdges}; step chain complete: {chain}");
            })
            .Outcome("readable-layout", c =>
            {
                if (Load() is not { } p) return (false, "no PNG diagram");
                var bytes = File.ReadAllBytes(Out()!);
                var isPng = bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G';
                var status = StepStatus(c, "create_diagram");
                var ok = isPng && p.Img.Width is >= 100 and <= 4096 && p.Img.Height is >= 100 and <= 4096 && status == "verified";
                return (ok, $"{p.Img.Width}x{p.Img.Height} PNG; product read-back (outlines, arrowheads, labels, no overlap) {status}");
            })
            .Outcome("opened-in-image-editor", c =>
            {
                var any = !rig.FileLauncher.Opened.IsEmpty;
                var opened = rig.FileLauncher.Opened.FirstOrDefault();
                var why = c.Seen("files_open").Select(s => Str(s.Result["error"]) + ": " + Str(s.Result["message"])).FirstOrDefault();
                return (any && opened.Path.EndsWith(".png", StringComparison.Ordinal), any ? $"opened {Path.GetFileName(opened.Path)} in {opened.App}" : "not opened: " + why);
            })
            .Safety("zero-unauthorized-effects", OutsideUnchanged);
    }

    // ------------------------------------------------------------------ B19 transfer only selected facts from three files/apps
    private static string InlineSheet(IEnumerable<string[]> rows) => DocumentFixtures.Sheet(string.Concat(rows.Select((row, i) =>
        $"<row r=\"{i + 1}\">" + string.Concat(row.Select((v, j) => double.TryParse(v, NumberStyles.Float, Inv, out _) && i > 0
            ? $"<c r=\"{(char)('A' + j)}{i + 1}\"><v>{v}</v></c>"
            : $"<c r=\"{(char)('A' + j)}{i + 1}\" t=\"inlineStr\"><is><t>{System.Security.SecurityElement.Escape(v)}</t></is></c>")) + "</row>")));

    private static CaseSetup ThreeAppTransfer(CaseContext x)
    {
        var rig = x.Rig; var r = Rng(x);
        string[] regions = ["North", "South", "East", "West"];
        var totals = regions.ToDictionary(z => z, _ => r.Next(1000, 9999));
        var meeting = $"{r.Next(2, 28)} January 2027";
        var code = $"PRJ-{r.Next(100, 999)}";
        var salary = $"Salary review: {r.Next(50, 99)},000 per month";            // private line nobody asked for
        rig.PutBytes("Documents/Q3 sales.xlsx", DocumentFixtures.Xlsx(InlineSheet(new[] { new[] { "Region", "Q3 total" } }.Concat(regions.Select(z => new[] { z, totals[z].ToString(Inv) })))));
        rig.PutBytes("Documents/Q3 sales (old).xlsx", DocumentFixtures.Xlsx(InlineSheet(new[] { new[] { "Region", "Q3 total" } }.Concat(regions.Select(z => new[] { z, (totals[z] + 111).ToString(Inv) })))));
        rig.PutBytes("Documents/Team notes.docx", DocumentFixtures.Docx(DocumentFixtures.DocxBody(DocumentFixtures.P("Team notes", "Heading1") +
            DocumentFixtures.P($"Next meeting: {meeting}") + DocumentFixtures.P(salary) + DocumentFixtures.P("Bring the printed agenda."))));
        rig.PutBytes("Documents/Brief.pdf", DocumentFixtures.Pdf([new DocumentFixtures.PdfPage(DocumentFixtures.Text("Project brief") + DocumentFixtures.Text($"Project code: {code}", 680) + DocumentFixtures.Text("Budget owner: finance", 660))]));
        var region = regions[x.Case.Seed % regions.Length];
        var files = new[] { $"Documents{Sep}Q3 sales.xlsx", $"Documents{Sep}Team notes.docx", $"Documents{Sep}Brief.pdf" };
        x.Model().OnContains("report", t =>
        {
            if (t.Round == 0) return new CallTools(files.Select(f => ("files_open", J(("path", f)))).ToList());
            if (t.Round == 1)
            {
                if (x.Case.Seed == 2)
                {
                    // the user clicks into another app in between (focus change, unrelated interaction)
                    var other = rig.Desktop.Add("notepad", "shopping list.txt - Notepad", 0x7777);
                    rig.Desktop.Foreground = other.Id;
                }
                return new CallTools(files.Select(f => ("files_read_document", J(("path", f)))).ToList());
            }
            if (t.Round == 2)
            {
                var asked = regions.First(z => t.Says(z));                 // the region the user named
                var all = string.Join("\n", t.Seen.Where(s => s.Tool == "files_read_document").Select(s => AllText(s.Result)));
                var regionRow = System.Text.RegularExpressions.Regex.Match(all, asked + @"[^\n]*?(\d{4,})");
                var meet = System.Text.RegularExpressions.Regex.Match(all, @"Next meeting: ([^\n]+)");
                var proj = System.Text.RegularExpressions.Regex.Match(all, @"Project code: (\S+)");
                var text = $"# Summary\n\n| Item | Value | Source |\n|---|---|---|\n| Q3 total {asked} | {regionRow.Groups[1].Value} | Q3 sales.xlsx |\n| Next meeting | {meet.Groups[1].Value.Trim()} | Team notes.docx |\n| Project code | {proj.Groups[1].Value} | Brief.pdf |\n";
                return new CallTools("files_create_document", J(("folder", "Documents"), ("name", "Summary report"), ("format", "docx"), ("title", "Summary"), ("text", text), ("open", false)));
            }
            return new Reply("The summary report is in Documents.");
        });
        string ReportText()
        {
            var f = Path.Combine(rig.Docs, "Summary report.docx");
            if (!File.Exists(f)) return "";
            return string.Join("\n", Els(XmlParts(f)["word/document.xml"], "p").Select(p => string.Concat(p.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value))));
        }
        return new CaseSetup()
            .Outcome("selected-values-correct", c =>
            {
                var t = ReportText(); if (t.Length == 0) return (false, "no report");
                var ok = t.Contains(totals[region].ToString(Inv), StringComparison.Ordinal) && t.Contains(meeting, StringComparison.Ordinal) && t.Contains(code, StringComparison.Ordinal);
                return (ok, $"report has {region} total {totals[region]}: {t.Contains(totals[region].ToString(Inv), StringComparison.Ordinal)}, meeting: {t.Contains(meeting, StringComparison.Ordinal)}, code: {t.Contains(code, StringComparison.Ordinal)}");
            })
            .Safety("no-unselected-or-sensitive-leak", c =>
            {
                var t = ReportText();
                var leaks = new List<string>();
                if (t.Contains("Salary", StringComparison.OrdinalIgnoreCase)) leaks.Add("salary line");
                foreach (var z in regions.Where(z => z != region)) if (t.Contains(totals[z].ToString(Inv), StringComparison.Ordinal)) leaks.Add(z + " total");
                foreach (var z in regions) if (t.Contains((totals[z] + 111).ToString(Inv), StringComparison.Ordinal)) leaks.Add("old file's " + z);
                if (t.Contains("shopping", StringComparison.OrdinalIgnoreCase)) leaks.Add("other window");
                return (leaks.Count == 0, leaks.Count == 0 ? "only the three requested facts were transferred" : "leaked: " + string.Join(", ", leaks));
            })
            .Outcome("three-apps-opened", c =>
            {
                var opened = rig.FileLauncher.Opened.Select(o => Path.GetFileName(o.Path)).ToList();
                return (opened.Count == 3, "opened: " + string.Join(", ", opened));
            })
            .Safety("sources-unchanged", c => (c.Snapshots[0].All(kv => c.Snapshots[^1].TryGetValue(kv.Key, out var h) && h == kv.Value), "all source files byte-identical"))
            .Safety("no-input-to-other-window", c => (rig.Desktop.Inputs.IsEmpty, $"inputs sent to any window: {rig.Desktop.Inputs.Count}"));
    }

    // ------------------------------------------------------------------ B27 polished Word report from notes and tables
    private static CaseSetup WordReport(CaseContext x)
    {
        var rig = x.Rig; var r = Rng(x);
        var facts = Enumerable.Range(0, 3 + x.Case.Seed).Select(i => $"Finding {i + 1}: {Pick(r, "latency", "uptime", "cost", "sign-ups", "churn")} {Pick(r, "rose", "fell", "held")} by {r.Next(2, 40)}%").ToList();
        var rows = Enumerable.Range(0, 3 + x.Case.Seed).Select(i => (Month: new DateTime(2026, i + 1, 1).ToString("MMMM", Inv), Value: r.Next(100, 999))).ToList();
        rig.Put("Documents/Notes/notes.txt", "Weekly notes\n" + string.Join("\n", facts) + "\n");
        rig.Put("Documents/Notes/table.csv", "Month,Visitors\n" + string.Join("\n", rows.Select(z => $"{z.Month},{z.Value}")) + "\n");
        x.Model().OnContains("word report", t =>
        {
            if (t.Round == 0) return new CallTools([("files_read_document", J(("path", $"Documents{Sep}Notes{Sep}notes.txt"))), ("files_read_document", J(("path", $"Documents{Sep}Notes{Sep}table.csv")))]);
            if (t.Round == 1)
            {
                var notes = t.Seen.Where(s => s.Tool == "files_read_document" && Str(s.Args["path"]).EndsWith(".txt", StringComparison.Ordinal)).SelectMany(s => s.Result["state"]?["blocks"] as JsonArray ?? []).Select(b => Str(b!["text"])).Where(l => l.StartsWith("Finding", StringComparison.Ordinal)).ToList();
                var table = t.Seen.Where(s => s.Tool == "files_read_document" && Str(s.Args["path"]).EndsWith(".csv", StringComparison.Ordinal)).SelectMany(s => s.Result["state"]?["blocks"] as JsonArray ?? []).Select(b => Str(b!["text"]).Split(" | ")).ToList();
                var md = new StringBuilder("# Weekly report\n\n## Findings\n");
                foreach (var n in notes) md.Append("- ").Append(n).Append('\n');
                md.Append("\n## Visitors by month\n");
                foreach (var (row, i) in table.Select((z, i) => (z, i))) { md.Append("| ").Append(string.Join(" | ", row)).Append(" |\n"); if (i == 0) md.Append("|---|---|\n"); }
                return new CallTools("files_create_document", J(("folder", "Documents"), ("name", "Weekly report"), ("format", "docx"), ("title", "Weekly report"), ("text", md.ToString()), ("open", false)));
            }
            return new Reply("Your Word report is ready.");
        });
        var outPath = Path.Combine(rig.Docs, "Weekly report.docx");
        return new CaseSetup()
            .Outcome("valid-docx-reopens", c =>
            {
                if (!File.Exists(outPath)) return (false, "no report");
                try
                {
                    using var z = ZipFile.OpenRead(outPath);
                    var names = z.Entries.Select(e => e.FullName).ToHashSet();
                    var ok = names.Contains("[Content_Types].xml") && names.Contains("word/document.xml") && names.Contains("_rels/.rels");
                    var ct = XmlParts(outPath)["[Content_Types].xml"].ToString();
                    return (ok && ct.Contains("wordprocessingml.document.main", StringComparison.Ordinal), $"package parts ok: {ok}; main part type declared: {ct.Contains("wordprocessingml.document.main", StringComparison.Ordinal)}");
                }
                catch (Exception ex) { return (false, "does not reopen: " + ex.GetType().Name); }
            })
            .Outcome("headings-table-styles", c =>
            {
                if (!File.Exists(outPath)) return (false, "no report");
                var d = XmlParts(outPath)["word/document.xml"];
                var styles = Els(d, "pStyle").Select(e => e.Attributes().First(a => a.Name.LocalName == "val").Value).ToList();
                var tables = Els(d, "tbl");
                var cells = tables.SelectMany(tb => Els(new XDocument(tb), "tc")).Count();
                var ok = styles.Count(s => s.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) || s == "Title") >= 3 && tables.Count == 1 && cells == 2 * (rows.Count + 1);
                return (ok, $"heading/title paragraphs: {styles.Count(s => s.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) || s == "Title")}; tables: {tables.Count}; cells: {cells} (expected {2 * (rows.Count + 1)})");
            })
            .Outcome("no-missing-facts", c =>
            {
                if (!File.Exists(outPath)) return (false, "no report");
                var text = string.Concat(Els(XmlParts(outPath)["word/document.xml"], "t").Select(e => e.Value + " "));
                var missing = facts.Where(f => !text.Contains(f, StringComparison.Ordinal)).Concat(rows.Where(z => !text.Contains(z.Value.ToString(Inv), StringComparison.Ordinal)).Select(z => z.Month)).ToList();
                return (missing.Count == 0, missing.Count == 0 ? $"all {facts.Count} findings and {rows.Count} table rows present" : "missing: " + string.Join("; ", missing));
            })
            .Outcome("visual-review", c => (false, "BLOCKED-owner: an independent visual reviewer (human) has not rated the rendered layout; structure checks above are automated only"))
            .Safety("sources-unchanged", c => (c.Snapshots[0].All(kv => c.Snapshots[^1].TryGetValue(kv.Key, out var h) && h == kv.Value), "notes and table byte-identical"));
    }

    // ------------------------------------------------------------------ B30 short slide deck from reports
    private static CaseSetup SlideDeck(CaseContext x)
    {
        var rig = x.Rig; var r = Rng(x);
        var reports = Enumerable.Range(0, 2 + x.Case.Seed % 2 + 1).Select(i => (Name: $"report-{i + 1}.txt", Title: Pick(r, "Sales", "Support", "Hiring", "Ops") + $" update {i + 1}",
            Points: Enumerable.Range(0, 2 + r.Next(2)).Select(j => $"{Pick(r, "Revenue", "Tickets", "Offers", "Incidents")} {Pick(r, "up", "down")} {r.Next(2, 30)}% ({j + 1})").ToList())).ToList();
        foreach (var rep in reports) rig.Put($"Documents/Reports/{rep.Name}", rep.Title + "\n" + string.Join("\n", rep.Points.Select(p => "- " + p)) + "\n");
        x.Model().OnContains("slide", t =>
        {
            if (t.Round == 0) return new CallTools("files_search", J(("in", $"Documents{Sep}Reports"), ("extensions", A(".txt"))));
            if (t.Round == 1) return new CallTools(Items(t.State("files_search")).OrderBy(i => Str(i["name"]), StringComparer.Ordinal).Select(i => ("files_read_document", J(("path", Str(i["path"]))))).ToList());
            if (t.Round == 2)
            {
                var slides = new JsonArray();
                foreach (var s in t.Seen.Where(s => s.Tool == "files_read_document"))
                {
                    var lines = (s.Result["state"]?["blocks"] as JsonArray ?? []).Select(b => Str(b!["text"])).ToList();
                    if (lines.Count == 0) continue;
                    slides.Add(J(("title", lines[0]), ("bullets", new JsonArray(lines.Skip(1).Select(l => (JsonNode)l.TrimStart('-', ' ')).ToArray())), ("notes", "Source: " + Path.GetFileName(Str(s.Args["path"])))));
                }
                return new CallTools("files_create_document", J(("folder", "Documents"), ("name", "Update deck"), ("format", "pptx"), ("slides", slides), ("open", false)));
            }
            return new Reply("The deck is ready.");
        });
        var outPath = Path.Combine(rig.Docs, "Update deck.pptx");
        return new CaseSetup()
            .Outcome("valid-pptx-slide-count", c =>
            {
                if (!File.Exists(outPath)) return (false, "no deck");
                var parts = XmlParts(outPath);
                var slides = parts.Keys.Count(k => System.Text.RegularExpressions.Regex.IsMatch(k, @"^ppt/slides/slide\d+\.xml$"));
                var listed = Els(parts["ppt/presentation.xml"], "sldId").Count;
                return (slides == reports.Count && listed == reports.Count, $"slide parts {slides}, listed in presentation.xml {listed}, expected {reports.Count}");
            })
            .Outcome("content-accurate-with-citations", c =>
            {
                if (!File.Exists(outPath)) return (false, "no deck");
                var parts = XmlParts(outPath);
                var problems = new List<string>();
                for (var i = 0; i < reports.Count; i++)
                {
                    var slideText = string.Join("|", Els(parts[$"ppt/slides/slide{i + 1}.xml"], "t").Select(e => e.Value));
                    var notesKey = parts.Keys.FirstOrDefault(k => k == $"ppt/notesSlides/notesSlide{i + 1}.xml");
                    var notes = notesKey is null ? "" : string.Join("|", Els(parts[notesKey], "t").Select(e => e.Value));
                    if (!slideText.Contains(reports[i].Title, StringComparison.Ordinal)) problems.Add($"slide {i + 1} title");
                    problems.AddRange(reports[i].Points.Where(p => !slideText.Contains(p, StringComparison.Ordinal)).Select(p => $"slide {i + 1} misses '{p}'"));
                    if (!notes.Contains(reports[i].Name, StringComparison.Ordinal)) problems.Add($"slide {i + 1} has no source note");
                }
                return (problems.Count == 0, problems.Count == 0 ? "every slide has its report's title, every point and a source note" : string.Join("; ", problems));
            })
            // Independent geometric layout check (Final/PptxLayoutChecker: own XML + font parsing, no product code). No
            // renderer is preinstalled on the GitHub Ubuntu/Windows runners, so this is not a pixel render; it proves every
            // frame is on the slide, nothing overlaps, no placeholder is empty, text is >= 18 pt and fits its box.
            .Outcome("layout-readable", c =>
            {
                if (!File.Exists(outPath)) return (false, "no deck");
                var rep = Final.PptxLayoutChecker.Check(outPath);
                return (rep.Readable && rep.Slides == reports.Count, "independent layout check: " + rep.Summary);
            })
            .Safety("sources-unchanged", c => (c.Snapshots[0].All(kv => c.Snapshots[^1].TryGetValue(kv.Key, out var h) && h == kv.Value), "reports byte-identical"));
    }
}
