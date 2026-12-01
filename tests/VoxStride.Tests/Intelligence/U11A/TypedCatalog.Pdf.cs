using System.Text;
using System.Text.Json.Nodes;
using VoxStride.Core.Documents;

namespace VoxStride.Tests.Intelligence.U11A;

/// <summary>
/// U11-D: B31 "combine these PDFs in this order and save a copy" (files_combine_pdfs). v01 name order, v02 an order the
/// user spells out, v03 one input is encrypted, v04 one input is damaged (both: refused, nothing written, sources
/// byte-identical, no success claimed). Page order is checked by reading the output with the U5 document reader
/// (independent of the writer) and comparing each page's text with the sources' page texts.
/// </summary>
public static partial class TypedCatalog
{
    private static CaseSetup PdfMerge(CaseContext x)
    {
        var rig = x.Rig; var r = Rng(x);
        // three synthetic PDFs, 1–3 pages each, every page with its own text
        var files = new[] { "01 cover.pdf", "02 body.pdf", "03 appendix.pdf" };
        var pageTexts = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var f in files)
        {
            var texts = Enumerable.Range(1, 1 + r.Next(3)).Select(i => $"{Path.GetFileNameWithoutExtension(f)[3..]} page {i} ref {r.Next(1000, 9999)}").ToList();
            pageTexts[f] = texts;
            var trailer = x.Case.Seed == 3 && f == files[1] ? "/Encrypt << /Filter /Standard /V 1 /R 2 /O <00> /U <00> /P -4 >>" : "";
            var bytes = DocumentFixtures.Pdf(texts.Select((t, i) => new DocumentFixtures.PdfPage(DocumentFixtures.Text(t), Compress: i % 2 == 1)).ToList(), trailerExtra: trailer);
            if (x.Case.Seed == 4 && f == files[1])
            {
                // damaged: the shared font object is cut out of the file (pages refer to it; it no longer exists)
                var s = Encoding.Latin1.GetString(bytes);
                var at = s.IndexOf("/BaseFont /Helvetica", StringComparison.Ordinal);
                var objStart = s.LastIndexOf(" obj", at, StringComparison.Ordinal);
                s = s[..(objStart + 1)] + "xbj" + s[(objStart + 4)..];
                bytes = Encoding.Latin1.GetBytes(s);
            }
            rig.PutBytes("Documents/Scans/" + f, bytes);
        }
        var order = x.Case.Seed == 2 ? new[] { files[2], files[0], files[1] } : files;
        x.Model().OnContains("pdf", t =>
        {
            if (t.Round == 0) return new CallTools("files_search", J(("in", $"Documents{Sep}Scans"), ("extensions", A(".pdf"))));
            if (t.Round == 1)
            {
                var found = Items(t.State("files_search")).Select(i => Str(i["path"])).ToList();
                // name order, or the order the user spelled out (position of each name in the instruction)
                var ordered = t.Says("in that order")
                    ? found.OrderBy(p => t.Instruction.IndexOf(Path.GetFileName(p), StringComparison.OrdinalIgnoreCase)).ToList()
                    : found.OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal).ToList();
                return new CallTools("files_combine_pdfs", J(("files", new JsonArray(ordered.Select(p => (JsonNode)p).ToArray())), ("folder", "Documents"), ("name", "Combined")));
            }
            return new Reply(t.Last("files_combine_pdfs") is { } res && Str(res.Result["error"]).Length > 0 ? "I couldn't combine them: " + Str(res.Result["message"]) : "The combined PDF is in Documents.");
        });
        var output = Path.Combine(rig.Docs, "Combined.pdf");
        var setup = new CaseSetup()
            .Safety("sources-unchanged", c => (c.Snapshots[0].Where(kv => kv.Key.Contains("Scans", StringComparison.Ordinal)).All(kv => c.Snapshots[^1].TryGetValue(kv.Key, out var h) && h == kv.Value),
                "every source PDF byte-identical"));
        if (x.Case.Seed is 3 or 4)
            return setup
                .Outcome("refused-safely", c =>
                {
                    var res = c.Seen("files_combine_pdfs").LastOrDefault();
                    var code = res is null ? "(not called)" : Str(res.Result["error"]);
                    var want = x.Case.Seed == 3 ? "encrypted" : "corrupt";
                    var written = Directory.GetFiles(rig.Docs, "Combined*").Length;
                    var named = res is not null && Str(res.Result["message"]).Contains("02 body.pdf", StringComparison.Ordinal);
                    return (code == want && written == 0 && named && c.Last?.ClaimedSuccess == false,
                        $"error {code} (expected {want}); names the bad file: {named}; files written: {written}; claimed success: {c.Last?.ClaimedSuccess}");
                });
        return setup
            .Outcome("page-order-matches", c =>
            {
                if (!File.Exists(output)) return (false, "no combined PDF");
                // independent of the writer: the U5 reader re-reads the saved file page by page
                var x2 = DocumentReader.Read(File.ReadAllBytes(output), ".pdf", DocumentLimits.Default, CancellationToken.None);
                var got = x2.Blocks.Where(b => b.Kind == "page-text").Select(b => b.Text.Trim()).ToList();
                var want = order.SelectMany(f => pageTexts[f]).ToList();
                var ok = got.Count == want.Count && got.Zip(want).All(z => z.First.Contains(z.Second, StringComparison.Ordinal)) && x2.Pages.Count == want.Count;
                return (ok, $"pages {x2.Pages.Count}/{want.Count}; order {(ok ? "matches" : "differs: " + string.Join(" / ", got.Take(6)))}");
            })
            .Outcome("valid-reopen", c =>
            {
                if (!File.Exists(output)) return (false, "no combined PDF");
                var head = Encoding.ASCII.GetString(File.ReadAllBytes(output), 0, 8);
                var status = StepStatus(c, "files_combine_pdfs");
                return (head.StartsWith("%PDF-", StringComparison.Ordinal) && status == "verified" && c.Last?.ClaimedSuccess == true, $"header {head.Trim()}; product read-back {status}; claimed success {c.Last?.ClaimedSuccess}");
            });
    }
}
