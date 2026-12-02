using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using VoxStride.Contracts;
using VoxStride.Core.Documents;

namespace VoxStride.Desktop;

/// <summary>
/// Windows OCR, loaded on the first OCR request from the "ocr" subfolder (VoxStride.Ocr.dll + the Windows SDK projection)
/// in its own load context. The projection is deliberately not next to the app: Microsoft.Data.Sqlite probes for
/// Windows.Storage.ApplicationData in it when the store opens, which loaded the 25 MB projection on every start (startup
/// series run 46771911617: host 57 → 93 ms). VoxStride's own assemblies (Core, Contracts) are shared with the app, so the
/// component's engine is the app's <see cref="IOcrEngine"/>.
/// </summary>
public sealed class OcrComponent : IOcrEngine
{
    private readonly Lazy<Loaded> _engine = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>A class, not a tuple: a field typed with AssemblyLoadContext would load System.Runtime.Loader at startup.</summary>
    private sealed class Loaded(IOcrEngine engine, AssemblyLoadContext context)
    {
        public IOcrEngine Engine { get; } = engine;
        public AssemblyLoadContext Context { get; } = context;
    }

    // the component's load context is the contextual one while it works (it flows into its worker tasks), so names that
    // WinRT.Runtime looks up by string resolve inside the component
    public Task<OcrText> RecognizeImageAsync(byte[] image, CancellationToken ct)
    {
        var c = Engine();
        using (c.Context.EnterContextualReflection()) return c.Engine.RecognizeImageAsync(image, ct);
    }

    public Task<IReadOnlyList<OcrText>> RecognizePdfPagesAsync(byte[] pdf, IReadOnlyList<int> pages, CancellationToken ct)
    {
        var c = Engine();
        using (c.Context.EnterContextualReflection()) return c.Engine.RecognizePdfPagesAsync(pdf, pages, ct);
    }

    private Loaded Engine()
    {
        try { return _engine.Value; }
        catch (Exception ex) when (ex is not OcrUnavailableException)
        {
            Log.Warn("ocr", $"OCR component failed to load: {ex.GetType().Name}");
            throw new OcrUnavailableException("The text-recognition part of VoxStride didn't load, so I can't read text in pictures. Reinstalling VoxStride should fix it.");
        }
    }

    private static Loaded Load()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "ocr");
        var main = Path.Combine(dir, "VoxStride.Ocr.dll");
        if (!File.Exists(main))
            throw new OcrUnavailableException("The text-recognition part of VoxStride is missing, so I can't read text in pictures. Reinstalling VoxStride should fix it.");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var context = new ComponentContext(dir);
        var asm = context.LoadFromAssemblyPath(main);
        var type = asm.GetType("VoxStride.Ocr.WindowsOcrEngine", throwOnError: true)!;
        IOcrEngine engine;
        using (context.EnterContextualReflection()) engine = (IOcrEngine)Activator.CreateInstance(type)!;
        Log.Info("ocr", $"OCR component loaded in {sw.ElapsedMilliseconds} ms");
        return new Loaded(engine, context);
    }

    /// <summary>Loads the component's own files from its folder; everything else (VoxStride.Core/Contracts, .NET) comes
    /// from the app, so shared types are the same types.</summary>
    private sealed class ComponentContext(string dir) : AssemblyLoadContext("VoxStride.Ocr", isCollectible: false)
    {
        private static readonly HashSet<string> Own = new(StringComparer.OrdinalIgnoreCase) { "VoxStride.Ocr", "Microsoft.Windows.SDK.NET", "WinRT.Runtime" };

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name is null || !Own.Contains(name.Name)) return null;   // the app's copy
            var path = Path.Combine(dir, name.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }
}
