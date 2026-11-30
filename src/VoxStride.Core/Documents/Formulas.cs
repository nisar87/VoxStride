using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VoxStride.Core.Documents;

/// <summary>A1-style cell references: column 0-based, row 1-based (Excel's limits: XFD, 1,048,576).</summary>
public readonly record struct CellRef(int Col, int Row)
{
    public const int MaxCol = 16_383;
    public const int MaxRow = 1_048_576;

    public static bool TryParse(string text, out CellRef r)
    {
        r = default;
        var s = text.Replace("$", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        var i = 0; var col = 0;
        while (i < s.Length && s[i] is >= 'A' and <= 'Z' && i < 3) { col = col * 26 + (s[i] - 'A' + 1); i++; }
        if (i == 0 || i == s.Length || col - 1 > MaxCol) return false;
        if (!int.TryParse(s.AsSpan(i), NumberStyles.None, CultureInfo.InvariantCulture, out var row) || row < 1 || row > MaxRow) return false;
        r = new CellRef(col - 1, row);
        return true;
    }

    public static string Column(int index)
    {
        var s = "";
        for (index++; index > 0; index = (index - 1) / 26) s = (char)('A' + (index - 1) % 26) + s;
        return s;
    }

    public static string Name(int col, int row) => Column(col) + row.ToString(CultureInfo.InvariantCulture);
    public override string ToString() => Name(Col, Row);
}

/// <summary>Formula text helpers: relative-reference shifting (for shared formulas).</summary>
public static partial class FormulaText
{
    [GeneratedRegex(@"(?<![A-Za-z0-9_.])(\$?)([A-Za-z]{1,3})(\$?)([0-9]{1,7})(?![A-Za-z0-9_(])")]
    private static partial Regex RefPattern();

    /// <summary>Shifts relative references by the given offsets, leaving $-anchored parts, strings and quoted names alone.</summary>
    public static string Shift(string formula, int dRow, int dCol)
    {
        if (dRow == 0 && dCol == 0) return formula;
        var sb = new StringBuilder();
        foreach (var (seg, code) in Segments(formula))
        {
            if (!code) { sb.Append(seg); continue; }
            sb.Append(RefPattern().Replace(seg, m =>
            {
                if (!CellRef.TryParse(m.Groups[2].Value + m.Groups[4].Value, out var r)) return m.Value;
                var col = m.Groups[1].Value == "$" ? r.Col : r.Col + dCol;
                var row = m.Groups[3].Value == "$" ? r.Row : r.Row + dRow;
                if (col < 0 || row < 1) return "#REF!";
                return m.Groups[1].Value + CellRef.Column(col) + m.Groups[3].Value + row.ToString(CultureInfo.InvariantCulture);
            }));
        }
        return sb.ToString();
    }

    /// <summary>Splits formula text into code and literal parts ("strings" and 'quoted sheet names').</summary>
    internal static IEnumerable<(string Text, bool Code)> Segments(string f)
    {
        var start = 0;
        for (var i = 0; i < f.Length; i++)
        {
            if (f[i] is not ('"' or '\'')) continue;
            if (i > start) yield return (f[start..i], true);
            var q = f[i];
            var j = i + 1;
            while (j < f.Length)
            {
                if (f[j] == q) { if (j + 1 < f.Length && f[j + 1] == q) { j += 2; continue; } break; }
                j++;
            }
            var end = Math.Min(j + 1, f.Length);
            yield return (f[i..end], false);
            start = end; i = end - 1;
        }
        if (start < f.Length) yield return (f[start..], true);
    }

    /// <summary>Function names used in a formula (upper case), outside strings. Newer functions are stored with a
    /// prefix (_xlfn.WEBSERVICE, _xlfn._xlws.FILTER); the prefix is removed so they are judged by their real name.
    /// Add-in calls keep their "_XLL." prefix, which is never an allowed function.</summary>
    public static IEnumerable<string> Functions(string formula) =>
        Segments(formula).Where(s => s.Code).SelectMany(s => FunctionPattern().Matches(s.Text).Select(m => Unprefix(m.Groups[1].Value.ToUpperInvariant())));

    internal static string Unprefix(string name)
    {
        foreach (var p in new[] { "_XLFN.", "_XLWS.", "_XLPM." })
            while (name.StartsWith(p, StringComparison.Ordinal)) name = name[p.Length..];
        return name;
    }

    [GeneratedRegex(@"([A-Za-z_][A-Za-z0-9_.]*)\s*\(")]
    private static partial Regex FunctionPattern();
}

/// <summary>
/// Which formulas are dangerous to open or to write. Reading never calculates anything; this only labels formulas that
/// reach outside the workbook (programs via DDE, web services, other files) or can send the user somewhere (HYPERLINK).
/// Writing accepts only a small set of plain calculation functions over this workbook's cells.
/// </summary>
public static partial class FormulaPolicy
{
    private static readonly HashSet<string> Dangerous = new(StringComparer.OrdinalIgnoreCase)
    {
        "WEBSERVICE", "CALL", "REGISTER", "REGISTER.ID", "EXEC", "RTD", "HYPERLINK", "IMAGE", "DDE", "DDEAUTO", "FILTERXML",
        "IMPORTXML", "IMPORTDATA", "IMPORTHTML", "IMPORTRANGE", "IMPORTFEED", "STOCKHISTORY", "INFO", "CELL", "INDIRECT",
        "ENCODEURL", "TRANSLATE", "DETECTLANGUAGE", "PY", "COPILOT",
    };

    /// <summary>Functions VoxStride may write into a workbook.</summary>
    public static readonly IReadOnlySet<string> Writable = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "SUM", "AVERAGE", "MIN", "MAX", "COUNT", "COUNTA", "ROUND", "ABS", "PRODUCT", "IF", "IFERROR", "SUMIF", "COUNTIF",
        "AVERAGEIF", "AND", "OR", "NOT", "LEN", "UPPER", "LOWER", "TRIM", "CONCATENATE", "MEDIAN",
    };

    [GeneratedRegex(@"\[[^\]]*\.(xl[a-z]{1,2}|csv|ods)\]|\[\d+\]|[a-z]:\\|\\\\|https?:|file:", RegexOptions.IgnoreCase)]
    private static partial Regex ExternalPattern();

    public static bool IsRisky(string formula)
    {
        var f = formula.TrimStart('=');
        if (ExternalPattern().IsMatch(f)) return true;
        if (FormulaText.Segments(f).Any(s => s.Code && s.Text.Contains('|'))) return true; // DDE: =cmd|'/c calc'!A0
        return FormulaText.Functions(f).Any(fn => Dangerous.Contains(fn) || fn.StartsWith("_XLL.", StringComparison.Ordinal));
    }

    public static bool CanWrite(string formula, out string reason)
    {
        reason = "";
        var f = formula.TrimStart('=');
        if (f.Length == 0 || f.Length > 2000) { reason = "The formula is empty or too long."; return false; }
        if (IsRisky(f)) { reason = "That formula reaches outside the workbook (another file, a web service, a program or a link), so I won't write it."; return false; }
        if (f.Contains('[') || f.Contains('{')) { reason = "Table references and array constants aren't supported in formulas I write."; return false; }
        var unknown = FormulaText.Functions(f).Where(fn => !Writable.Contains(fn)).Distinct().ToList();
        if (unknown.Count > 0) { reason = $"I only write plain calculation formulas; {string.Join(", ", unknown)} isn't one I can write."; return false; }
        var depth = 0;
        foreach (var (seg, code) in FormulaText.Segments(f))
        {
            if (!code) { if (seg.Length < 2 || seg[^1] != seg[0]) { reason = "The formula has an unclosed quote."; return false; } continue; }
            foreach (var ch in seg) { if (ch == '(') depth++; else if (ch == ')' && --depth < 0) break; }
            if (depth < 0) break;
        }
        if (depth != 0) { reason = "The formula's brackets don't match."; return false; }
        return true;
    }
}

/// <summary>What the evaluator sees for one cell.</summary>
public readonly record struct EvalCell(double? Number, bool IsText, bool IsEmpty)
{
    public static EvalCell Empty => new(null, false, true);
    public static EvalCell Text => new(null, true, false);
    public static EvalCell Of(double d) => new(d, false, false);
}

/// <summary>
/// A small, independent evaluator for plain arithmetic formulas (+ - * / ^ %, parentheses, cell references and ranges,
/// SUM AVERAGE MIN MAX COUNT ROUND ABS PRODUCT MEDIAN). Used to store correct cached values in workbooks VoxStride writes
/// and to cross-check totals. Anything else returns false: the value is left to Excel, never guessed.
/// </summary>
public sealed class FormulaEvaluator(Func<string?, CellRef, EvalCell> lookup)
{
    private string _s = "";
    private int _i;
    private int _cells;
    public const int MaxRangeCells = 1_000_000;

    public bool TryEvaluate(string formula, out double value)
    {
        value = 0;
        _s = formula.TrimStart('='); _i = 0; _cells = 0;
        try
        {
            var v = Expr();
            Ws();
            if (_i != _s.Length || v is not { } d || !double.IsFinite(d)) return false;
            value = d;
            return true;
        }
        catch (FormatException) { return false; }
    }

    private void Ws() { while (_i < _s.Length && _s[_i] == ' ') _i++; }
    private bool Eat(char c) { Ws(); if (_i < _s.Length && _s[_i] == c) { _i++; return true; } return false; }

    private double? Expr()
    {
        var v = Term();
        while (true)
        {
            if (Eat('+')) v = Num(v) + Num(Term());
            else if (Eat('-')) v = Num(v) - Num(Term());
            else return v;
        }
    }

    private double? Term()
    {
        var v = Power();
        while (true)
        {
            if (Eat('*')) v = Num(v) * Num(Power());
            else if (Eat('/')) { var d = Num(Power()); if (d == 0) throw new FormatException("#DIV/0!"); v = Num(v) / d; }
            else return v;
        }
    }

    private double? Power()
    {
        var v = Unary();
        while (Eat('^')) v = Math.Pow(Num(v), Num(Unary()));
        return v;
    }

    private double? Unary()
    {
        if (Eat('-')) return -Num(Unary());
        if (Eat('+')) return Num(Unary());
        var v = Primary();
        while (Eat('%')) v = Num(v) / 100;
        return v;
    }

    private static double Num(double? v) => v ?? 0;

    private double? Primary()
    {
        Ws();
        if (_i >= _s.Length) throw new FormatException("end");
        if (Eat('(')) { var v = Expr(); if (!Eat(')')) throw new FormatException(")"); return v; }
        var c = _s[_i];
        if (char.IsDigit(c) || c == '.')
        {
            var start = _i;
            while (_i < _s.Length && (char.IsDigit(_s[_i]) || _s[_i] == '.')) _i++;
            if (_i < _s.Length && _s[_i] is 'E' or 'e') { _i++; if (_i < _s.Length && _s[_i] is '+' or '-') _i++; while (_i < _s.Length && char.IsDigit(_s[_i])) _i++; }
            return double.Parse(_s.AsSpan(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        var save = _i;
        if (TryFunctionName(out var fn)) return Call(fn);
        _i = save;
        var cells = Reference();
        if (cells.Count != 1) throw new FormatException("range outside a function");
        var cell = cells[0];
        if (cell.IsText) throw new FormatException("#VALUE!");
        return cell.Number ?? 0;
    }

    private bool TryFunctionName(out string name)
    {
        var start = _i;
        while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] is '.' or '_')) _i++;
        name = _s[start.._i].ToUpperInvariant();
        Ws();
        if (name.Length > 0 && _i < _s.Length && _s[_i] == '(') { _i++; return true; }
        return false;
    }

    private double? Call(string fn)
    {
        var nums = new List<double>();
        var args = new List<double?>();
        if (!Eat(')'))
        {
            do
            {
                Ws();
                var save = _i;
                List<EvalCell>? range = null;
                try { range = Reference(); Ws(); if (_i < _s.Length && _s[_i] is not (',' or ')')) { range = null; _i = save; } }
                catch (FormatException) { _i = save; }
                if (range is not null)
                {
                    foreach (var r in range) if (r.Number is { } d) nums.Add(d);
                    args.Add(range.Count == 1 ? range[0].Number : null);
                }
                else { var v = Expr(); nums.Add(Num(v)); args.Add(v); }
            } while (Eat(','));
            if (!Eat(')')) throw new FormatException(")");
        }
        return fn switch
        {
            "SUM" => nums.Sum(),
            "PRODUCT" => nums.Aggregate(1.0, (a, b) => a * b),
            "AVERAGE" => nums.Count == 0 ? throw new FormatException("#DIV/0!") : nums.Average(),
            "MIN" => nums.Count == 0 ? 0 : nums.Min(),
            "MAX" => nums.Count == 0 ? 0 : nums.Max(),
            "COUNT" => nums.Count,
            "MEDIAN" => nums.Count == 0 ? throw new FormatException("#NUM!") : Median(nums),
            "ABS" when args.Count == 1 => Math.Abs(Num(args[0])),
            "ROUND" when args.Count == 2 => Round(Num(args[0]), (int)Num(args[1])),
            _ => throw new FormatException("unsupported function " + fn),
        };
    }

    private static double Median(List<double> n)
    {
        var s = n.OrderBy(x => x).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    /// <summary>Excel rounds halves away from zero, also for negative digit counts (ROUND(1234,-2) = 1200).</summary>
    internal static double Round(double v, int digits)
    {
        if (digits >= 0)
            return Math.Abs(v) < 7.9e27 ? (double)Math.Round((decimal)v, Math.Min(digits, 28), MidpointRounding.AwayFromZero) : v; // decimal: 2.675 → 2.68 like Excel
        var f = Math.Pow(10, -digits);
        return Math.Round(v / f, MidpointRounding.AwayFromZero) * f;
    }

    /// <summary>A cell or range reference, optionally sheet-qualified (Sheet1!A1, 'My sheet'!A1:B4).</summary>
    private List<EvalCell> Reference()
    {
        Ws();
        string? sheet = null;
        var save = _i;
        if (_i < _s.Length && _s[_i] == '\'')
        {
            var sb = new StringBuilder(); _i++;
            while (_i < _s.Length) { if (_s[_i] == '\'') { if (_i + 1 < _s.Length && _s[_i + 1] == '\'') { sb.Append('\''); _i += 2; continue; } break; } sb.Append(_s[_i++]); }
            if (_i + 1 >= _s.Length || _s[_i + 1] != '!') throw new FormatException("sheet");
            _i += 2; sheet = sb.ToString();
        }
        else
        {
            var start = _i;
            while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] is '_' or '.')) _i++;
            if (_i < _s.Length && _s[_i] == '!') { sheet = _s[start.._i]; _i++; }
            else _i = save;
        }
        var a = OneRef();
        var b = a;
        if (_i < _s.Length && _s[_i] == ':') { _i++; b = OneRef(); }
        int c0 = Math.Min(a.Col, b.Col), c1 = Math.Max(a.Col, b.Col), r0 = Math.Min(a.Row, b.Row), r1 = Math.Max(a.Row, b.Row);
        long count = (long)(c1 - c0 + 1) * (r1 - r0 + 1);
        _cells += (int)Math.Min(count, MaxRangeCells + 1);
        if (_cells > MaxRangeCells) throw new FormatException("range too large");
        var list = new List<EvalCell>((int)count);
        for (var r = r0; r <= r1; r++) for (var c = c0; c <= c1; c++) list.Add(lookup(sheet, new CellRef(c, r)));
        return list;
    }

    private CellRef OneRef()
    {
        var start = _i;
        while (_i < _s.Length && (char.IsLetterOrDigit(_s[_i]) || _s[_i] == '$')) _i++;
        if (!CellRef.TryParse(_s[start.._i], out var r)) throw new FormatException("ref");
        return r;
    }
}
