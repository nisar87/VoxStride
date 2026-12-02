using System.Text.Json.Nodes;
using VoxStride.Contracts;
using VoxStride.Core.Documents;
using VoxStride.Core.Execution;
using VoxStride.Core.Json;

namespace VoxStride.Core.Tools;

/// <summary>
/// files_combine_pdfs (U11-D, B31): "combine these PDFs in this order and save a copy". Reads 2–20 PDFs inside the allowed
/// folders, copies their pages in the given order into a NEW PDF (never overwrites, sources are only read) with the bounded
/// U5 reader and <see cref="PdfCombiner"/>. Encrypted or damaged inputs are refused before anything is written. Same
/// approval semantics as the other create tools (a new file only; no approval card). Verified independently: the written
/// file is re-read and re-parsed by the reader, its page count and the order of page fingerprints (decoded content, size,
/// rotation) must equal the sources' pages in the requested order, and every source must still have its SHA-256.
/// </summary>
public sealed class CombinePdfsTool(FileScope scope, DocumentLimits? limits = null) : CreativeToolBase(scope)
{
    private readonly DocumentLimits _limits = limits ?? DocumentLimits.Default;

    public override ToolDefinition Definition { get; } = new(
        "files_combine_pdfs",
        "Combine 2 to 20 PDF files, in the order given, into a NEW PDF file (a copy; the originals are not changed). Page content is copied as it is; links inside the document and to web/mail addresses are kept; " +
        "bookmarks that open pages of these documents are kept; scripts, launch actions, attachments, form fields, media, signatures and bookmarks to web pages or other files are removed. " +
        "Password-protected or damaged PDFs are refused. Use files_search to find the files and put them in the order the user wants. Never overwrites.",
        Schema.Object(
            ("files", Schema.Array("The PDFs in the order their pages should appear", Schema.Str("A PDF file, e.g. 'Documents\\\\Scans\\\\part 1.pdf'", null, 400), PdfCombiner.MaxFiles), true),
            ("folder", FolderArg, true),
            ("name", NameArg, true)),
        RiskTier.LowReversible, true);

    public override async ValueTask<ToolValidation> ValidateAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var files = args["files"] is JsonArray arr ? arr.Select(n => n?.GetValue<string>() ?? "").ToList() : [];
        if (files.Count is < 2 or > PdfCombiner.MaxFiles) return ToolValidation.Invalid("invalid", $"Give 2 to {PdfCombiner.MaxFiles} PDFs to combine.");
        if (!TryTarget(args, "pdf", out var target, out var err)) return ToolValidation.Invalid("path_not_allowed", err);
        var paths = new List<string>(); var inputs = new List<byte[]>(); var hashes = new List<string>();
        long total = 0;
        foreach (var f in files)
        {
            if (!Scope.TryResolve(f, out var path, out err)) return ToolValidation.Invalid("path_not_allowed", err);
            if (!File.Exists(path)) return ToolValidation.Invalid("not_found", $"I couldn't find {Path.GetFileName(path)}.");
            if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase)) return ToolValidation.Invalid("type_not_allowed", $"{Path.GetFileName(path)} isn't a PDF.");
            var len = new FileInfo(path).Length;
            if (len > _limits.MaxFileBytes || (total += len) > PdfCombiner.MaxOutputBytes) return ToolValidation.Invalid("too_large", "The PDFs are too large to combine safely.");
            var bytes = await File.ReadAllBytesAsync(path, ct);
            paths.Add(path); inputs.Add(bytes); hashes.Add(Developer.CodeWorkspace.Sha256(bytes));
        }
        try
        {
            var r = PdfCombiner.Combine(inputs, _limits, ct);
            // the expected page sequence comes from the reader on the SOURCES, not from the writer
            var expected = inputs.SelectMany(b => PdfTextExtractor.PageFingerprints(b, new ReadBudget(_limits, ct))).ToList();
            if (expected.Count != r.Pages) return ToolValidation.Invalid("render_failed", "The combined PDF didn't check out, so nothing was saved.");
            ctx.Items["target"] = target; ctx.Items["bytes"] = r.Bytes; ctx.Items["result"] = r; ctx.Items["expected"] = expected;
            ctx.Items["sources"] = paths; ctx.Items["hashes"] = hashes;
        }
        catch (PdfInputRejectedException ex)
        {
            return ToolValidation.Invalid(ex.Code, Path.GetFileName(paths[ex.Input]) + ": " + ex.Message + " Nothing was saved.");
        }
        catch (DocumentRejectedException ex) { return ToolValidation.Invalid(ex.Code, ex.Message + " Nothing was saved."); }
        return ToolValidation.Valid();
    }

    public override async ValueTask<ToolResult> ExecuteAsync(JsonObject args, ToolContext ctx, CancellationToken ct)
    {
        var target = (string)ctx.Items["target"]; var bytes = (byte[])ctx.Items["bytes"]; var r = (PdfCombiner.Result)ctx.Items["result"];
        var sources = (List<string>)ctx.Items["sources"];
        ctx.EnsureCanWrite(ct);
        try { await WriteNewAsync(target, bytes, ct); }
        catch (IOException) when (File.Exists(target)) { return ToolResult.Fail("exists", "A file with that name appeared just now; nothing was overwritten."); }
        var state = new JsonObject
        {
            ["path"] = target, ["pages"] = r.Pages,
            ["order"] = new JsonArray(sources.Select((s, i) => (JsonNode)new JsonObject { ["file"] = Path.GetFileName(s), ["pages"] = r.PagesPerFile[i] }).ToArray()),
            ["removedActiveItems"] = r.RemovedActiveItems,
            ["bookmarks"] = r.Bookmarks,
            ["note"] = "Page content copied as it is; links inside the document and to web/mail addresses kept; " + (r.Bookmarks > 0 ? $"{r.Bookmarks} bookmark(s) kept. " : "") + "Form fields, signatures, scripts, launch actions, attachments, media and bookmarks to web pages or other files were not carried over." +
                (r.RemovedActiveItems > 0 ? $" {r.RemovedActiveItems} active or embedded item(s) were removed from the pages." : "") + (r.DroppedExtras ? " Some page extras (thumbnails, page actions) were left out." : ""),
        };
        return ToolResult.Ok(state, $"I combined {sources.Count} PDFs ({r.Pages} pages) into {Path.GetFileName(target)}.", false, [target]);
    }

    public override ValueTask<ToolVerification> VerifyAsync(JsonObject args, ToolResult result, ToolContext ctx, CancellationToken ct)
    {
        if (result.Outcome != ToolOutcome.Success) return ValueTask.FromResult(new ToolVerification(false, result.Outcome));
        var target = (string)ctx.Items["target"]; var written = (byte[])ctx.Items["bytes"];
        var expected = (List<string>)ctx.Items["expected"];
        var sources = (List<string>)ctx.Items["sources"]; var hashes = (List<string>)ctx.Items["hashes"];
        string? problem = null;
        var disk = ReadBack(target, (int)Math.Min(int.MaxValue, PdfCombiner.MaxOutputBytes));
        if (disk is null) problem = "the file isn't there";
        else if (!disk.AsSpan().SequenceEqual(written)) problem = "the file isn't what was written";
        else
        {
            try
            {
                var got = PdfTextExtractor.PageFingerprints(disk, new ReadBudget(_limits, ct));
                if (got.Count != expected.Count) problem = $"it has {got.Count} pages, expected {expected.Count}";
                else if (PdfTextExtractor.CountBookmarks(disk, new ReadBudget(_limits, ct)) is var marks && marks != ((PdfCombiner.Result)ctx.Items["result"]).Bookmarks)
                    problem = $"it has {marks} bookmarks, expected {((PdfCombiner.Result)ctx.Items["result"]).Bookmarks}";
                else if (got.Select((g, i) => (g, i)).FirstOrDefault(z => z.g != expected[z.i]) is { g: not null } bad) problem = $"page {bad.i + 1} isn't the expected page";
            }
            catch (DocumentRejectedException ex) { problem = "it doesn't reopen: " + ex.Message; }
        }
        // the originals must be byte-for-byte what they were
        for (var i = 0; i < sources.Count && problem is null; i++)
        {
            try { if (Developer.CodeWorkspace.Sha256(File.ReadAllBytes(sources[i])) != hashes[i]) problem = $"{Path.GetFileName(sources[i])} changed"; }
            catch (IOException) { problem = $"{Path.GetFileName(sources[i])} can't be read back"; }
        }
        return ValueTask.FromResult(problem is null
            ? new ToolVerification(true, ToolOutcome.Success, $"I combined {sources.Count} PDFs into {Path.GetFileName(target)}: {expected.Count} pages in the requested order, checked by reopening it; the originals are unchanged.")
            : new ToolVerification(false, ToolOutcome.Unknown, "The combined PDF didn't check out: " + problem + "."));
    }
}
