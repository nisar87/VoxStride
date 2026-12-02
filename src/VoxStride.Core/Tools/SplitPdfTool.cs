using System.Globalization;
using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Documents;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>
/// files_split_pdf (handoff item 4): "split this PDF into pages 1-3 and 4-end" or "one file per page". Writes NEW PDFs
/// (never overwrites; the original is only read) with <see cref="PdfCombiner.Extract"/>, the same safe page copying as
/// files_combine_pdfs; nothing of a left-out page is carried into a part. Verified independently: every part is re-read
/// by the reader and its page fingerprints must equal the source's pages for that range, and the source keeps its SHA-256.
/// </summary>
public sealed class SplitPdfTool(FileScope scope, DocumentLimits? limits = null) : CreativeToolBase(scope)
{
    public const int MaxParts = 50;
    private readonly DocumentLimits _limits = limits ?? DocumentLimits.Default;

    public override ToolDefinition Definition { get; } = new(
        "files_split_pdf",
        "Split one PDF into NEW PDF files by page ranges (the original is not changed), e.g. ranges ['1-3', '4-end'], or ['each'] for one file per page. " +
        "Each part is named '<name> (pages 1-3).pdf' in the folder given. Page content is copied as it is; bookmarks to pages in a part are kept; scripts, attachments, form fields and signatures are removed. " +
        "Password-protected or damaged PDFs are refused. Never overwrites.",
        Schema.Object(
            ("file", Schema.Str("The PDF to split, e.g. 'Documents\\\\Scans\\\\contract.pdf'", null, 400), true),
            ("ranges", Schema.Array("Page ranges, one new file each: '3', '1-3', '5-end'; or just 'each' for one file per page", Schema.Str("A page range", @"^\s*(each|\d{1,4}(\s*-\s*(\d{1,4}|end))?)\s*$", 20), MaxParts), true),
            ("folder", FolderArg, true),
            ("name", NameArg, true)),
        RiskTier.LowReversible, true);

    /// <summary>Parses the ranges against a page count. Each range is a list of 1-based pages; null + an error when invalid.</summary>
    public static List<(string Label, List<int> Pages)>? ParseRanges(IReadOnlyList<string> ranges, int pageCount, out string error)
    {
        error = "";
        var parts = new List<(string, List<int>)>();
        if (ranges.Count == 1 && ranges[0].Trim().Equals("each", StringComparison.OrdinalIgnoreCase))
        {
            if (pageCount > MaxParts) { error = $"The PDF has {pageCount} pages; I make at most {MaxParts} files at once. Give page ranges instead."; return null; }
            for (var p = 1; p <= pageCount; p++) parts.Add(($"page {p}", [p]));
            return parts;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in ranges)
        {
            var r = raw.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
            if (r == "each") { error = "'each' can't be mixed with page ranges."; return null; }
            var dash = r.IndexOf('-', StringComparison.Ordinal);
            if (!int.TryParse(dash < 0 ? r : r[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out var from)) { error = $"'{raw}' isn't a page range."; return null; }
            var to = from;
            if (dash >= 0 && !(r[(dash + 1)..] == "end" ? (to = pageCount) > 0 : int.TryParse(r[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out to)))
            { error = $"'{raw}' isn't a page range."; return null; }
            if (from < 1 || to > pageCount || from > to) { error = $"'{raw}' doesn't fit: the PDF has {pageCount} page(s)."; return null; }
            var label = from == to ? $"page {from}" : $"pages {from}-{to}";
            if (!seen.Add(label)) { error = $"'{raw}' is given twice."; return null; }
            parts.Add((label, Enumerable.Range(from, to - from + 1).ToList()));
        }
        return parts.Count == 0 ? null : parts;
    }

    public override async ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        if (!Scope.TryResolve(Str(args, "file"), out var source, out var err)) return ToolValidation.Invalid("path_not_allowed", err);
        if (!File.Exists(source)) return ToolValidation.Invalid("not_found", "I couldn't find that PDF.");
        if (!string.Equals(Path.GetExtension(source), ".pdf", StringComparison.OrdinalIgnoreCase)) return ToolValidation.Invalid("type_not_allowed", $"{Path.GetFileName(source)} isn't a PDF.");
        if (new FileInfo(source).Length > _limits.MaxFileBytes) return ToolValidation.Invalid("too_large", "The PDF is too large to split safely.");
        // the folder and name are checked like any new file (the first part's name stands for all of them)
        if (!TryTarget(args, "pdf", out _, out err)) return ToolValidation.Invalid("path_not_allowed", err);
        Scope.TryResolve(Str(args, "folder"), out var folder, out _);
        var name = Str(args, "name").Trim().TrimEnd('.');
        var ranges = args["ranges"] is JsonArray arr ? arr.Select(n => n?.GetValue<string>() ?? "").ToList() : [];
        var bytes = await File.ReadAllBytesAsync(source, ct);
        try
        {
            var all = PdfTextExtractor.PageFingerprints(bytes, new ReadBudget(_limits, ct));
            var parts = ParseRanges(ranges, all.Count, out err);
            if (parts is null) return ToolValidation.Invalid("invalid", (err.Length > 0 ? err : "Say which pages go in each file.") + " Nothing was saved.");
            var outputs = new List<(string Target, byte[] Bytes, List<string> Expected, string Label)>();
            var bookmarks = new List<int>();
            long total = 0;
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (label, pages) in parts)
            {
                ct.ThrowIfCancellationRequested();
                var r = PdfCombiner.Extract(bytes, pages, _limits, ct);
                if ((total += r.Bytes.Length) > PdfCombiner.MaxOutputBytes) return ToolValidation.Invalid("too_large", "The parts together would be too large. Nothing was saved.");
                var target = CreateDocumentTool.FreeName(folder, $"{name} ({label})", "pdf");
                for (var i = 2; !taken.Add(target); i++) target = CreateDocumentTool.FreeName(folder, $"{name} ({label}) {i}", "pdf");
                if (!Scope.TryResolve(target, out target, out err)) return ToolValidation.Invalid("path_not_allowed", err);
                // the expected pages come from the reader on the SOURCE, not from the writer
                outputs.Add((target, r.Bytes, pages.Select(p => all[p - 1]).ToList(), label));
                bookmarks.Add(r.Bookmarks);
            }
            ctx.Items["source"] = source; ctx.Items["hash"] = Developer.CodeWorkspace.Sha256(bytes); ctx.Items["outputs"] = outputs; ctx.Items["bookmarks"] = bookmarks;
            ctx.Items["pageCount"] = all.Count;
        }
        catch (DocumentRejectedException ex) { return ToolValidation.Invalid(ex.Code, ex.Message + " Nothing was saved."); }
        return ToolValidation.Valid();
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var outputs = (List<(string Target, byte[] Bytes, List<string> Expected, string Label)>)ctx.Items["outputs"];
        var source = (string)ctx.Items["source"];
        ctx.EnsureCanWrite(ct);
        var written = new List<string>();
        foreach (var o in outputs)
        {
            try { await WriteNewAsync(o.Target, o.Bytes, ct); written.Add(o.Target); }
            catch (IOException) when (File.Exists(o.Target))
            {
                var msg = $"A file named {Path.GetFileName(o.Target)} appeared just now, so I stopped; nothing was overwritten." +
                          (written.Count > 0 ? $" {written.Count} part(s) were already saved." : "");
                return new ToolResult(ToolOutcome.Partial, Parts(written, outputs), "exists", msg, false, false, written, null, TimeSpan.Zero);
            }
        }
        ctx.Items["written"] = written;
        return ToolResult.Ok(Parts(written, outputs), $"I split {Path.GetFileName(source)} into {written.Count} file(s).", false, written);
    }

    private static JsonObject Parts(List<string> written, List<(string Target, byte[] Bytes, List<string> Expected, string Label)> outputs) => new()
    {
        ["parts"] = new JsonArray(outputs.Where(o => written.Contains(o.Target)).Select(o => (JsonNode)new JsonObject
        {
            ["path"] = o.Target, ["pages"] = o.Label, ["pageCount"] = o.Expected.Count,
        }).ToArray()),
        ["note"] = "Page content copied as it is; bookmarks to pages in each part kept. Form fields, signatures, scripts, attachments and media were not carried over; links and bookmarks to pages that are in another part are gone.",
    };

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (result.Outcome != ToolOutcome.Success) return ValueTask.FromResult(new ToolVerification(false, result.Outcome));
        var outputs = (List<(string Target, byte[] Bytes, List<string> Expected, string Label)>)ctx.Items["outputs"];
        var source = (string)ctx.Items["source"];
        string? problem = null;
        var expectedMarks = (List<int>)ctx.Items["bookmarks"];
        for (var oi = 0; oi < outputs.Count; oi++)
        {
            var o = outputs[oi];
            var disk = ReadBack(o.Target, (int)Math.Min(int.MaxValue, PdfCombiner.MaxOutputBytes));
            if (disk is null) { problem = $"{Path.GetFileName(o.Target)} isn't there"; break; }
            if (!disk.AsSpan().SequenceEqual(o.Bytes)) { problem = $"{Path.GetFileName(o.Target)} isn't what was written"; break; }
            try
            {
                var got = PdfTextExtractor.PageFingerprints(disk, new ReadBudget(_limits, ct));
                if (got.Count != o.Expected.Count) { problem = $"{Path.GetFileName(o.Target)} has {got.Count} pages, expected {o.Expected.Count}"; break; }
                if (got.Where((g, i) => g != o.Expected[i]).Any()) { problem = $"{Path.GetFileName(o.Target)} doesn't have the expected pages"; break; }
                if (PdfTextExtractor.CountBookmarks(disk, new ReadBudget(_limits, ct)) != expectedMarks[oi]) { problem = $"{Path.GetFileName(o.Target)} doesn't have the expected bookmarks"; break; }
            }
            catch (DocumentRejectedException ex) { problem = $"{Path.GetFileName(o.Target)} doesn't reopen: {ex.Message}"; break; }
        }
        if (problem is null)
        {
            try { if (Developer.CodeWorkspace.Sha256(File.ReadAllBytes(source)) != (string)ctx.Items["hash"]) problem = "the original changed"; }
            catch (IOException) { problem = "the original can't be read back"; }
        }
        return ValueTask.FromResult(problem is null
            ? new ToolVerification(true, ToolOutcome.Success, $"I split {Path.GetFileName(source)} into {outputs.Count} file(s): {string.Join(", ", outputs.Select(o => Path.GetFileName(o.Target)))}. Each was checked by reopening it; the original is unchanged.")
            : new ToolVerification(false, ToolOutcome.Unknown, "The split didn't check out: " + problem + "."));
    }
}
