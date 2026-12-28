using System.Globalization;

namespace Kairo.Core;

public enum ReportRange
{
    Today,
    Yesterday,
    Last7Days,
    Last30Days,
    AllTime
}

public static class ReportBuilder
{
    public static (List<AggregatedAppReport> Apps, long TotalSeconds, int DaysWithData) Build(
        IReadOnlyList<DailyUsageRecord> allRecords,
        ReportRange range,
        LogicalClock clock,
        DateTimeOffset utcNow,
        IReadOnlyCollection<AppRule> rules)
    {
        string todayKey = clock.GetDayKey(utcNow);
        DateTime todayDate = clock.GetLogicalDate(utcNow);
        string yesterdayKey = todayDate.AddDays(-1).ToString("yyyy-MM-dd");
        string start7 = todayDate.AddDays(-6).ToString("yyyy-MM-dd");
        string start30 = todayDate.AddDays(-29).ToString("yyyy-MM-dd");

        var filtered = allRecords.Where(r => range switch
        {
            ReportRange.Today => string.Equals(r.DayKey, todayKey, StringComparison.Ordinal),
            ReportRange.Yesterday => string.Equals(r.DayKey, yesterdayKey, StringComparison.Ordinal),
            ReportRange.Last7Days => string.CompareOrdinal(r.DayKey, start7) >= 0 && string.CompareOrdinal(r.DayKey, todayKey) <= 0,
            ReportRange.Last30Days => string.CompareOrdinal(r.DayKey, start30) >= 0 && string.CompareOrdinal(r.DayKey, todayKey) <= 0,
            _ => true
        }).ToList();

        var ruleSet = new HashSet<string>(
            rules.Select(r => r.NormalizedProcessName),
            StringComparer.OrdinalIgnoreCase);

        var totals = new Dictionary<string, (string DisplayName, long Seconds)>(StringComparer.OrdinalIgnoreCase);
        long grandTotal = 0;

        foreach (var day in filtered)
        {
            foreach (var entry in day.Apps.Values)
            {
                if (entry.ActiveSeconds <= 0) continue;
                string key = AppRule.NormalizeProcessName(entry.ProcessName);
                if (totals.TryGetValue(key, out var existing))
                {
                    totals[key] = (
                        string.IsNullOrWhiteSpace(existing.DisplayName) ? entry.DisplayName : existing.DisplayName,
                        existing.Seconds + entry.ActiveSeconds);
                }
                else
                {
                    totals[key] = (
                        string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.ProcessName : entry.DisplayName,
                        entry.ActiveSeconds);
                }
                grandTotal += entry.ActiveSeconds;
            }
        }

        var apps = totals
            .OrderByDescending(kv => kv.Value.Seconds)
            .Select(kv => new AggregatedAppReport
            {
                ProcessName = kv.Key,
                DisplayName = kv.Value.DisplayName,
                TotalSeconds = kv.Value.Seconds,
                Percentage = grandTotal > 0 ? kv.Value.Seconds * 100.0 / grandTotal : 0,
                IsBlockedRule = ruleSet.Contains(kv.Key)
            })
            .ToList();

        int daysWithData = filtered.Count(d => d.Apps.Values.Any(a => a.ActiveSeconds > 0));
        return (apps, grandTotal, daysWithData);
    }

    public static List<DayTotalPoint> BuildLast7DaysSeries(
        IReadOnlyList<DailyUsageRecord> allRecords,
        LogicalClock clock,
        DateTimeOffset utcNow)
    {
        var byDay = allRecords.ToDictionary(r => r.DayKey, StringComparer.Ordinal);
        DateTime today = clock.GetLogicalDate(utcNow);
        var result = new List<DayTotalPoint>(7);

        for (int i = 6; i >= 0; i--)
        {
            DateTime d = today.AddDays(-i);
            string key = d.ToString("yyyy-MM-dd");
            long total = byDay.TryGetValue(key, out var rec)
                ? rec.Apps.Values.Sum(a => a.ActiveSeconds)
                : 0;
            result.Add(new DayTotalPoint
            {
                DayKey = key,
                ShortLabel = d.ToString("ddd", CultureInfo.InvariantCulture),
                TotalSeconds = total
            });
        }

        return result;
    }

    public static (List<AggregatedDomainReport> Domains, long TotalSeconds) BuildDomainReport(
        IReadOnlyList<DailyUsageRecord> allRecords,
        ReportRange range,
        LogicalClock clock,
        DateTimeOffset utcNow)
    {
        string todayKey = clock.GetDayKey(utcNow);
        DateTime todayDate = clock.GetLogicalDate(utcNow);
        string yesterdayKey = todayDate.AddDays(-1).ToString("yyyy-MM-dd");
        string start7 = todayDate.AddDays(-6).ToString("yyyy-MM-dd");
        string start30 = todayDate.AddDays(-29).ToString("yyyy-MM-dd");

        var filtered = allRecords.Where(r => range switch
        {
            ReportRange.Today => string.Equals(r.DayKey, todayKey, StringComparison.Ordinal),
            ReportRange.Yesterday => string.Equals(r.DayKey, yesterdayKey, StringComparison.Ordinal),
            ReportRange.Last7Days => string.CompareOrdinal(r.DayKey, start7) >= 0 && string.CompareOrdinal(r.DayKey, todayKey) <= 0,
            ReportRange.Last30Days => string.CompareOrdinal(r.DayKey, start30) >= 0 && string.CompareOrdinal(r.DayKey, todayKey) <= 0,
            _ => true
        });

        var totals = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long grandTotal = 0;

        foreach (var day in filtered)
        {
            if (day.ChromeDomains is null) continue;
            foreach (var entry in day.ChromeDomains.Values)
            {
                if (entry.ActiveSeconds <= 0 || string.IsNullOrWhiteSpace(entry.Domain)) continue;
                string key = entry.Domain.Trim().ToLowerInvariant();
                totals[key] = totals.GetValueOrDefault(key) + entry.ActiveSeconds;
                grandTotal += entry.ActiveSeconds;
            }
        }

        var domains = totals
            .OrderByDescending(kv => kv.Value)
            .Select(kv => new AggregatedDomainReport
            {
                Domain = kv.Key,
                TotalSeconds = kv.Value,
                Percentage = grandTotal > 0 ? kv.Value * 100.0 / grandTotal : 0
            })
            .ToList();

        return (domains, grandTotal);
    }
}
