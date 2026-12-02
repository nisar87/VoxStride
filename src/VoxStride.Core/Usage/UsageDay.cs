namespace VoxStride.Core.Usage;

/// <summary>
/// The day the daily usage limit counts: the user's LOCAL calendar day, from local midnight. It used to be the UTC day,
/// so in Pakistan the limit reset at 05:00 (owner report 2026-12-02). Every budget check, the usage ledger and the
/// Settings/usage screens use this one definition so they always agree.
/// </summary>
public static class UsageDay
{
    /// <summary>Today's date in the local time zone of <paramref name="time"/>.</summary>
    public static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    /// <summary>Local midnight that starts <paramref name="day"/>, with that moment's own offset.</summary>
    public static DateTimeOffset Start(DateOnly day, TimeZoneInfo zone)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // A zone that skips midnight (a DST change at 00:00) has no such local time: start at the first valid minute.
        while (zone.IsInvalidTime(midnight)) midnight = midnight.AddMinutes(1);
        return new DateTimeOffset(midnight, zone.GetUtcOffset(midnight));
    }

    /// <summary>Local midnight that started today.</summary>
    public static DateTimeOffset StartOfToday(TimeProvider time) => Start(Today(time), time.LocalTimeZone);

    /// <summary>Local midnight that starts tomorrow: when the daily limit resets.</summary>
    public static DateTimeOffset NextReset(TimeProvider time) => Start(Today(time).AddDays(1), time.LocalTimeZone);
}
