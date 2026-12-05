using System.Globalization;

namespace VoxStride.Core.Ux;

/// <summary>
/// The user's own date, time and time zone for the AI's instructions (owner report 2026-12-05: the model was never told
/// the time, so it guessed and acted on UTC). Everything about "today", "tomorrow", "at 7 PM" or "every day" is meant in
/// the user's local time, wherever they are: the zone is the PC's own Windows time zone.
/// </summary>
public static class LocalClock
{
    public static string Note(TimeProvider time, TimeZoneInfo? zone = null)
    {
        var tz = zone ?? TimeZoneInfo.Local;
        var now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), tz);
        var offset = tz.GetUtcOffset(now.UtcDateTime);
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        var name = tz.IsDaylightSavingTime(now) ? tz.DaylightName : tz.StandardName;
        return $"\n\nThe user's local date and time now: {now.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)} " +
               $"({name}, UTC{sign}{offset.Duration():hh\\:mm}). Every time the user mentions (today, tomorrow, tonight, \"at 7\", every day) is in this local time; never assume UTC.";
    }
}
