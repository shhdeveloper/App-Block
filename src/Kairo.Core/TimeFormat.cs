namespace Kairo.Core;

public static class TimeFormat
{
    public static string DurationShort(long totalSeconds)
    {
        if (totalSeconds < 0) totalSeconds = 0;
        long hours = totalSeconds / 3600;
        long minutes = (totalSeconds % 3600) / 60;
        long seconds = totalSeconds % 60;

        if (hours > 0)
            return minutes > 0 ? $"{hours}h {minutes}m" : $"{hours}h";
        if (minutes > 0)
            return $"{minutes}m";
        return $"{seconds}s";
    }

    public static string DurationPrecise(long totalSeconds)
    {
        if (totalSeconds < 0) totalSeconds = 0;
        long hours = totalSeconds / 3600;
        long minutes = (totalSeconds % 3600) / 60;
        long seconds = totalSeconds % 60;

        if (hours > 0)
            return $"{hours:D2}:{minutes:D2}:{seconds:D2}";
        return $"{minutes:D2}:{seconds:D2}";
    }

    public static string DurationHoursMinutes(long totalSeconds)
    {
        if (totalSeconds < 0) totalSeconds = 0;
        long hours = totalSeconds / 3600;
        long minutes = (totalSeconds % 3600) / 60;
        if (hours == 0 && minutes == 0 && totalSeconds > 0)
            return "< 1m";
        if (hours == 0)
            return $"{minutes}m";
        return $"{hours}h {minutes:D2}m";
    }

    public static string Countdown(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalHours >= 1)
            return $"{(int)span.TotalHours:D2}:{span.Minutes:D2}:{span.Seconds:D2}";
        return $"{span.Minutes:D2}:{span.Seconds:D2}";
    }
}
