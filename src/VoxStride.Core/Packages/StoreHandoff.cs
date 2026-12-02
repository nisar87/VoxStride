using System.Text.RegularExpressions;
using VoxStride.Core.Diagnostics;

namespace VoxStride.Core.Packages;

/// <summary>Opens the Microsoft Store app (Windows' own) at a search, so the USER chooses and installs the app there.</summary>
public interface IStoreLauncher
{
    /// <summary>Opens exactly a <see cref="StoreLink.SearchUri"/> link. Returns false if Windows refused.</summary>
    bool Open(string storeUri);
    /// <summary>Did a Store window start at or after <paramref name="launchedUtc"/> (waits briefly), was one already open, or none?</summary>
    Task<SettingsWindowCheck> CheckAsync(DateTime launchedUtc, CancellationToken ct);
}

/// <summary>
/// Handoff item 4 (Microsoft Store source). VoxStride does not install from the Store itself: that would mean accepting the
/// Store's terms for the user and Store apps can be paid. It opens the Store at a search for the app; the user picks it and
/// presses Get. Only a fixed <c>ms-windows-store://search/?query=</c> link with a checked, escaped app name is ever opened.
/// </summary>
public static partial class StoreLink
{
    public const string Prefix = "ms-windows-store://search/?query=";

    /// <summary>An app name of letters (any script), digits, spaces and . + - &amp; ' , 1–60 characters.</summary>
    public static bool IsValidQuery(string q) => q.Length is > 0 and <= 60 && QueryPattern().IsMatch(q) && q.Any(char.IsLetterOrDigit);

    public static string SearchUri(string query)
    {
        var q = Regex.Replace(query.Trim(), @"\s+", " ");
        if (!IsValidQuery(q)) throw new ArgumentException("not a valid Store search", nameof(query));
        return Prefix + Uri.EscapeDataString(q);
    }

    /// <summary>True only for a link this class would build (the Windows launcher re-checks before opening).</summary>
    public static bool IsSearchUri(string uri)
    {
        if (!uri.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        try { var q = Uri.UnescapeDataString(uri[Prefix.Length..]); return IsValidQuery(q) && SearchUri(q) == uri; }
        catch (Exception ex) when (ex is ArgumentException or UriFormatException) { return false; }
    }

    [GeneratedRegex(@"\A[\p{L}\p{M}\p{Nd} .+\-&',]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex QueryPattern();
}
