namespace Kairo.Core;

/// <summary>
/// Calculates logical days anchored to a configurable timezone (default: Asia/Tehran UTC+03:30)
/// and daily reset hour (default: 03:00 AM).
/// </summary>
public sealed class LogicalClock
{
    public static readonly TimeSpan DefaultUtcOffset = TimeSpan.FromMinutes(210); // UTC+03:30 (IRST)
    public const int DefaultResetHour = 3;

    public TimeSpan UtcOffset { get; }
    public int ResetHour { get; }

    public LogicalClock(TimeSpan? utcOffset = null, int resetHour = DefaultResetHour)
    {
        UtcOffset = utcOffset ?? DefaultUtcOffset;
        ResetHour = Math.Clamp(resetHour, 0, 23);
    }

    public static LogicalClock FromSettings(AppSettings settings)
    {
        var offset = TimeSpan.FromMinutes(settings.TimeZoneOffsetMinutes);
        return new LogicalClock(offset, settings.DayResetHour);
    }

    public DateTimeOffset ToLocalZone(DateTimeOffset utcNow) =>
        utcNow.ToOffset(UtcOffset);

    /// <summary>
    /// Returns the logical date key (yyyy-MM-dd) for the given UTC instant.
    /// Any time before ResetHour (e.g., 02:59 IRST) belongs to the previous day.
    /// </summary>
    public string GetDayKey(DateTimeOffset utcNow)
    {
        DateTimeOffset local = ToLocalZone(utcNow);
        DateTime logicalDate = local.Hour < ResetHour
            ? local.Date.AddDays(-1)
            : local.Date;
        return logicalDate.ToString("yyyy-MM-dd");
    }

    public DateTime GetLogicalDate(DateTimeOffset utcNow)
    {
        DateTimeOffset local = ToLocalZone(utcNow);
        return local.Hour < ResetHour
            ? local.Date.AddDays(-1)
            : local.Date;
    }

    public DateTimeOffset GetNextResetUtc(DateTimeOffset utcNow)
    {
        DateTimeOffset local = ToLocalZone(utcNow);
        DateTime nextResetLocalDate = local.Hour < ResetHour
            ? local.Date
            : local.Date.AddDays(1);
        var nextReset = new DateTimeOffset(
            nextResetLocalDate.Year,
            nextResetLocalDate.Month,
            nextResetLocalDate.Day,
            ResetHour, 0, 0,
            UtcOffset);
        return nextReset.ToUniversalTime();
    }

    public TimeSpan GetTimeUntilReset(DateTimeOffset utcNow)
    {
        TimeSpan diff = GetNextResetUtc(utcNow) - utcNow.ToUniversalTime();
        return diff < TimeSpan.Zero ? TimeSpan.Zero : diff;
    }

    public string FormatResetTime() => $"{ResetHour:00}:00";

    public string FormatOffsetLabel()
    {
        if (UtcOffset == TimeSpan.FromMinutes(210))
            return "IRST (UTC+03:30)";
        string sign = UtcOffset >= TimeSpan.Zero ? "+" : "-";
        var abs = UtcOffset.Duration();
        return $"UTC{sign}{abs.Hours:00}:{abs.Minutes:00}";
    }
}
