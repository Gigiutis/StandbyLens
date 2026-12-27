using System.Globalization;

namespace StandbyLens;

internal readonly record struct TimeWindow(DateTimeOffset Start, DateTimeOffset End)
{
    public bool Contains(DateTimeOffset value) => value >= Start && value < End;
    public TimeSpan Length => End - Start;
    public static readonly TimeSpan Margin = TimeSpan.FromHours(24);

    public static TimeWindow Recent(int hours, DateTimeOffset now)
    {
        var end = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
        return new(end.AddHours(-hours), end);
    }

    public static (TimeWindow Range, string? Error) Parse(
        string? from, string? until, TimeZoneInfo zone, DateTimeOffset now)
    {
        (DateTimeOffset Time, string? Error) ParseOne(string? text, string label)
        {
            if (!DateTime.TryParseExact(text?.Trim(), ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm"],
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) || local.Year < 2000 || local.Year > 9998)
                return (default, $"{label} needs a date and a 24-hour time, like 2026-06-10 18:45.");
            if (zone.IsInvalidTime(local))
                return (default, $"{label} falls in a clock change. That local time did not occur.");
            if (zone.IsAmbiguousTime(local))
                return (default, $"{label} occurs twice during a clock change. Choose UTC and enter both times in UTC.");
            return (new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime(), null);
        }

        var start = ParseOne(from, "Start");
        var end = ParseOne(until, "End");
        if ((start.Error ?? end.Error) is string error) return (default, error);
        if (start.Time >= end.Time) return (default, "Start must be earlier than end. For an overnight trip, check the end date.");
        if (end.Time > now) return (default, "The end is in the future. Check the time zone or choose an earlier end.");
        if (start.Time < now.AddDays(-30)) return (default, "Choose a start within the last 30 days.");
        if (end.Time - start.Time > TimeSpan.FromDays(7)) return (default, "Choose a window of seven days or less.");
        return (new(start.Time, end.Time), null);
    }
}

internal static class Clock
{
    public static string Show(this DateTimeOffset time, TimeZoneInfo zone, string format) =>
        TimeZoneInfo.ConvertTime(time, zone).ToString(format, CultureInfo.InvariantCulture);
    public static string Exact(this DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fffffff 'UTC'", CultureInfo.InvariantCulture);
    public static string Input(this DateTimeOffset time, TimeZoneInfo zone) => time.Show(zone, "yyyy-MM-dd HH:mm:ss");
    public static string Short(this DateTimeOffset time, TimeZoneInfo zone) => time.Show(zone, "HH:mm:ss");
    public static string Duration(TimeSpan value)
    {
        var parts = new List<string>();
        if (value.Days > 0) parts.Add($"{value.Days}d");
        if (value.Hours > 0) parts.Add($"{value.Hours}h");
        if (value.Minutes > 0) parts.Add($"{value.Minutes}m");
        if (value.Seconds > 0 || parts.Count == 0) parts.Add($"{value.Seconds}s");
        return string.Join(' ', parts);
    }
}
