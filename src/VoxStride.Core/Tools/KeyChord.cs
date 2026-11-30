namespace VoxStride.Core.Tools;

/// <summary>
/// One keyboard shortcut (U3, gap G-06): up to three modifiers (Ctrl, Shift, Alt) and one key from a fixed list, pressed
/// <see cref="Repeat"/> times. There is no free text here (text goes through ui_type_text with its own refusals) and no
/// Windows key: anything else is rejected while parsing.
/// </summary>
public sealed record KeyChord(bool Ctrl, bool Shift, bool Alt, string Key, int Repeat = 1)
{
    public const int MaxRepeat = 20;

    /// <summary>Keys VoxStride can press. Letters and digits are lower-case names of themselves.</summary>
    public static readonly IReadOnlySet<string> Keys = new HashSet<string>(StringComparer.Ordinal)
    {
        "enter", "tab", "escape", "space", "backspace", "delete", "home", "end", "pageup", "pagedown", "up", "down", "left", "right",
        "plus", "minus", "comma", "period",
        "f1", "f2", "f3", "f4", "f5", "f6", "f7", "f8", "f9", "f10", "f11", "f12",
        "a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m", "n", "o", "p", "q", "r", "s", "t", "u", "v", "w", "x", "y", "z",
        "0", "1", "2", "3", "4", "5", "6", "7", "8", "9",
    };

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["control"] = "ctrl", ["ctl"] = "ctrl", ["return"] = "enter", ["esc"] = "escape", ["del"] = "delete", ["pgup"] = "pageup", ["pgdn"] = "pagedown",
        ["page up"] = "pageup", ["page down"] = "pagedown", ["arrowup"] = "up", ["arrowdown"] = "down", ["arrowleft"] = "left", ["arrowright"] = "right",
        ["option"] = "alt", ["spacebar"] = "space", ["=" ] = "plus", ["-"] = "minus", [","] = "comma", ["."] = "period",
    };

    private static readonly HashSet<string> WindowsKeyNames = new(StringComparer.OrdinalIgnoreCase) { "win", "windows", "lwin", "rwin", "meta", "super", "cmd", "command", "start" };

    /// <summary>Keys you can sensibly press several times in a row (moving around); everything else is pressed once.</summary>
    public static readonly IReadOnlySet<string> RepeatableKeys = new HashSet<string>(StringComparer.Ordinal) { "up", "down", "left", "right", "tab", "pageup", "pagedown", "home", "end", "backspace", "delete", "space", "plus", "minus" };

    public bool HasModifier => Ctrl || Shift || Alt;

    public override string ToString() => string.Join("+", new[] { Ctrl ? "ctrl" : null, Shift ? "shift" : null, Alt ? "alt" : null, Key }.Where(x => x is not null))
                                         + (Repeat > 1 ? $" x{Repeat}" : "");

    /// <summary>Parses "ctrl+shift+s", "Alt + F4", "down". Returns null with a reason for anything outside the fixed set.</summary>
    public static KeyChord? Parse(string text, int repeat, out string? error)
    {
        error = null;
        var parts = (text ?? "").Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(p => Aliases.TryGetValue(p, out var a) ? a : p.ToLowerInvariant()).ToList();
        if ((text ?? "").TrimEnd().EndsWith("++", StringComparison.Ordinal)) parts.Add("plus");
        if (parts.Count is 0 or > 4) { error = "Give one shortcut, like ctrl+s or down."; return null; }
        if (parts.Any(WindowsKeyNames.Contains)) { error = "I don't press the Windows key: its shortcuts open Run, settings and other system tools. Tell me what you want and I'll use a safer way."; return null; }
        bool ctrl = false, shift = false, alt = false;
        foreach (var m in parts.Take(parts.Count - 1))
        {
            switch (m)
            {
                case "ctrl" when !ctrl: ctrl = true; break;
                case "shift" when !shift: shift = true; break;
                case "alt" when !alt: alt = true; break;
                default: error = $"\"{m}\" isn't a modifier I use (only ctrl, shift and alt)."; return null;
            }
        }
        var key = parts[^1];
        if (key is "ctrl" or "shift" or "alt") { error = "A modifier on its own does nothing; add the key, like ctrl+s."; return null; }
        if (!Keys.Contains(key)) { error = $"\"{key}\" isn't a key I can press."; return null; }
        if (repeat is < 1 or > MaxRepeat) { error = $"I can repeat a key 1 to {MaxRepeat} times."; return null; }
        if (repeat > 1 && (ctrl || alt || !RepeatableKeys.Contains(key))) { error = "Only movement keys (arrows, tab, page up/down…) can be repeated."; return null; }
        return new KeyChord(ctrl, shift, alt, key, repeat);
    }
}

/// <summary>What VoxStride decides about a key chord for a given window/control: refuse, ask the user, or press.</summary>
public sealed record KeyDecision(string? Refusal, string? ApprovalReason)
{
    public static readonly KeyDecision Allow = new(null, null);
    public bool Refused => Refusal is not null;
}

/// <summary>
/// Strict policy for key chords (extends audit F-01: VoxStride has no shell and no window may become one). Refused:
/// system shortcuts (Ctrl+Alt+Del, Ctrl+Shift+Esc, Alt+Tab, Ctrl+Esc, Alt+Esc, Alt+Space, any Ctrl+Alt chord, which are
/// often global hotkeys), every key into terminals, the Run box, Windows search/Start, Task Manager and Registry Editor,
/// address-bar shortcuts in File Explorer and browsers (an address bar runs what is typed into it), developer consoles
/// (F12, Ctrl+Shift+I/J/C) and IDE terminals/command palettes, permanent delete in File Explorer, and keys into password
/// fields. Asked first: Enter in any form (may send or submit), closing shortcuts (Alt+F4, Ctrl+W, Ctrl+F4, Ctrl+Q) and
/// Delete in File Explorer.
/// </summary>
public static class KeyPolicy
{
    public static readonly string[] Browsers = ["msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "iexplore", "arc", "msedgewebview2"];
    public static readonly string[] DeveloperTools = ["Code", "Code - Insiders", "devenv", "idea64", "pycharm64", "rider64", "webstorm64", "clion64", "sublime_text", "notepad++", "Cursor", "windsurf"];

    private static bool Is(string process, IEnumerable<string> list) => list.Any(p => process.Equals(p, StringComparison.OrdinalIgnoreCase));

    public static KeyDecision Evaluate(UiWindow w, UiElement? el, KeyChord k)
    {
        var proc = w.ProcessName;
        // the same places ui_type_text refuses (terminals, Run box, Explorer address bar), with or without a control
        if (UiSession.TypingRefusal(w, el ?? new UiElement("", "window", "", null, null, true, false, [], 0, 0, 0, 0, 0)) is { } typing) return new(typing, null);
        if (UiSession.IsCommandProcess(proc)) return new($"{proc} runs commands, so I don't press keys there. You can do it yourself.", null);
        if (el?.IsPassword == true) return new("That's a password field, so I don't press keys there.", null);

        // system-wide shortcuts: never from VoxStride
        if (k.Ctrl && k.Alt) return new("Ctrl+Alt shortcuts are often system-wide hotkeys, so I don't press them.", null);
        if (k.Ctrl && k.Shift && k.Key == "escape") return new("That opens Task Manager, which can end programs, so I don't press it.", null);
        if (k.Alt && k.Key is "tab" or "escape" or "space") return new("That switches windows or opens the system menu. Ask me to bring a window to the front instead.", null);
        if (k.Ctrl && !k.Alt && k.Key == "escape") return new("That opens the Start menu, which can start programs, so I don't press it.", null);

        // developer consoles execute script; IDE terminals and command palettes run commands
        if (k.Key == "f12" || (k.Ctrl && k.Shift && k.Key is "i" or "j" or "c" or "k"))
            return new("That opens developer tools or a console, which can run code, so I don't press it.", null);
        if (Is(proc, DeveloperTools) && ((k.Ctrl && k.Shift && k.Key is "p" or "n" or "e") || (k.Ctrl && k.Key is "j" or "k") || k.Key == "f1" || (k.Ctrl && k.Shift && k.Key == "5")))
            return new("In a code editor that shortcut opens a terminal or command palette, which can run commands, so I don't press it.", null);

        // address bars run what is typed into them
        if (proc.Equals("explorer", StringComparison.OrdinalIgnoreCase))
        {
            if ((k.Ctrl && k.Key is "l" or "e") || (k.Alt && k.Key == "d") || (!k.HasModifier && k.Key == "f4"))
                return new("That puts the cursor in File Explorer's address bar, which can run commands. Tell me the folder and I'll open it.", null);
            if (k.Shift && k.Key == "delete") return new("Shift+Delete deletes files permanently, so I don't press it. I can move files to the Recycle Bin instead.", null);
            if ((!k.Ctrl && !k.Alt && k.Key == "delete") || (k.Ctrl && k.Key == "d")) return new(null, "In File Explorer this moves the selected files to the Recycle Bin.");
        }
        if (Is(proc, Browsers) && ((k.Ctrl && k.Key is "l" or "k" or "e") || (k.Alt && k.Key == "d") || (!k.HasModifier && k.Key == "f6") || (k.Ctrl && k.Shift && k.Key == "delete")))
            return new("That goes to the browser's address bar or clears its data. Ask me to open the page and I'll use the browser tools.", null);

        // may be irreversible: the user confirms
        if (k.Key == "enter") return new(null, "Pressing Enter may send, submit or run something.");
        if ((k.Alt && k.Key == "f4") || (k.Ctrl && k.Key is "w" or "f4" or "q")) return new(null, "This closes a window or the app; unsaved work could be lost.");
        return KeyDecision.Allow;
    }
}
