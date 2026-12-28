using System.Text.Json.Serialization;

namespace Kairo.Core;

public enum RulePhase
{
    Normal = 0,
    Blocked = 1,
    Waiting = 2,
    GrantActive = 3
}

public sealed class AppRule
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string DisplayName { get; set; } = string.Empty;
    /// <summary>Executable process name without .exe (case-insensitive), e.g. "Telegram".</summary>
    public string ProcessName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    /// <summary>Default daily allowance before blocking (minutes).</summary>
    public int DailyLimitMinutes { get; set; } = 25;
    /// <summary>Wait cooldown required before each bonus grant (minutes).</summary>
    public int WaitMinutes { get; set; } = 5;
    /// <summary>Duration of each bonus session after waiting (minutes).</summary>
    public int GrantMinutes { get; set; } = 5;
    /// <summary>Show a small warning toast when this many minutes remain.</summary>
    public bool WarningEnabled { get; set; } = true;
    public int WarningMinutesLeft { get; set; } = 5;
    public int WarningDurationSeconds { get; set; } = 5;

    [JsonIgnore]
    public string NormalizedProcessName => NormalizeProcessName(ProcessName);

    public static string NormalizeProcessName(string raw)
    {
        string cleaned = raw.Trim();
        if (cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[..^4];
        return cleaned.Trim().ToLowerInvariant();
    }
}

public sealed class AppSettings
{
    public int Version { get; set; } = 1;
    /// <summary>Fixed offset in minutes from UTC. Default 210 = UTC+03:30 (Iran Standard Time).</summary>
    public int TimeZoneOffsetMinutes { get; set; } = 210;
    public string TimeZoneLabel { get; set; } = "Asia/Tehran";
    /// <summary>Hour of the day (0-23) when the daily allowance resets. Default 3 (03:00 AM).</summary>
    public int DayResetHour { get; set; } = 3;
    public int IdleThresholdSeconds { get; set; } = 120;
    public int PollIntervalMs { get; set; } = 1000;
    /// <summary>Default cooling-off wait required before uninstalling (minutes).</summary>
    public int UninstallCooldownMinutes { get; set; } = 10;
    /// <summary>Optional SHA-256 salted hash of PIN/passphrase to lock settings &amp; uninstall.</summary>
    public string? ProtectionPinHash { get; set; }
    public string? ProtectionPinSalt { get; set; }
    /// <summary>Global defaults applied to newly added rules.</summary>
    public int DefaultDailyLimitMinutes { get; set; } = 25;
    public int DefaultWaitMinutes { get; set; } = 5;
    public int DefaultGrantMinutes { get; set; } = 5;
    public int DefaultWarningMinutesLeft { get; set; } = 5;
    public int DefaultWarningDurationSeconds { get; set; } = 5;
    public bool LaunchOnStartup { get; set; } = true;
    public bool StartMinimized { get; set; } = true;
    public bool ShowGrantExpiryWarning { get; set; } = true;
    public int GrantExpiryWarningSeconds { get; set; } = 60;
    /// <summary>When set in the future, Strict Mode is active — only stricter changes are allowed.</summary>
    public DateTimeOffset? StrictModeEndsUtc { get; set; }
    public List<AppRule> Rules { get; set; } = CreateDefaultRules();

    public static List<AppRule> CreateDefaultRules() =>
    [
        new AppRule
        {
            DisplayName = "Telegram",
            ProcessName = "Telegram",
            Enabled = true,
            DailyLimitMinutes = 25,
            WaitMinutes = 5,
            GrantMinutes = 5,
            WarningEnabled = true,
            WarningMinutesLeft = 5,
            WarningDurationSeconds = 5
        }
    ];
}

public sealed class RuleDayState
{
    public string RuleId { get; set; } = string.Empty;
    public string DayKey { get; set; } = string.Empty;
    public RulePhase Phase { get; set; } = RulePhase.Normal;
    /// <summary>Active seconds consumed out of the daily allowance today.</summary>
    public int DailyUsedSeconds { get; set; }
    /// <summary>Warning already displayed for the daily allowance today.</summary>
    public bool DailyWarningShown { get; set; }
    /// <summary>UTC timestamp when the current Waiting phase finishes.</summary>
    public DateTimeOffset? WaitEndsUtc { get; set; }
    /// <summary>Remaining seconds in the current GrantActive session.</summary>
    public int GrantRemainingSeconds { get; set; }
    /// <summary>Warning already shown for the current grant session.</summary>
    public bool GrantWarningShown { get; set; }
    /// <summary>How many 5-minute bonus loops have been completed/granted today.</summary>
    public int LoopCount { get; set; }
    /// <summary>Total bonus seconds used today across loops.</summary>
    public int TotalBonusUsedSeconds { get; set; }
}

public sealed class RuntimeState
{
    public string CurrentDayKey { get; set; } = string.Empty;
    public Dictionary<string, RuleDayState> RuleStates { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTimeOffset? UninstallCooldownEndsUtc { get; set; }
    public DateTimeOffset LastUpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class AppUsageEntry
{
    public string ProcessName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public long ActiveSeconds { get; set; }
    public int[] HourlySeconds { get; set; } = new int[24];
}

public sealed class DomainUsageEntry
{
    public string Domain { get; set; } = string.Empty;
    public long ActiveSeconds { get; set; }
    public int[] HourlySeconds { get; set; } = new int[24];
}

public sealed class DailyUsageRecord
{
    public string DayKey { get; set; } = string.Empty;
    public DateTimeOffset LastUpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public Dictionary<string, AppUsageEntry> Apps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, DomainUsageEntry> ChromeDomains { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class UnlockToken
{
    public DateTimeOffset IssuedUtc { get; set; }
    public DateTimeOffset ExpiresUtc { get; set; }
    public string Reason { get; set; } = "uninstall";
    public string Nonce { get; set; } = Guid.NewGuid().ToString("N");
}

public sealed class RuleTickResult
{
    public required RuleDayState State { get; init; }
    public bool ShouldBlockProcess { get; init; }
    public bool JustTransitionedToBlocked { get; init; }
    public bool JustTransitionedToGrant { get; init; }
    public WarningRequest? Warning { get; init; }
}

public sealed class WarningRequest
{
    public required string Title { get; init; }
    public required string Message { get; init; }
    public int DurationSeconds { get; init; } = 5;
    public bool IsUrgent { get; init; }
    public string RuleId { get; init; } = string.Empty;
}

public sealed class AggregatedAppReport
{
    public string ProcessName { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public long TotalSeconds { get; init; }
    public double Percentage { get; init; }
    public bool IsBlockedRule { get; init; }
}

public sealed class AggregatedDomainReport
{
    public string Domain { get; init; } = string.Empty;
    public long TotalSeconds { get; init; }
    public double Percentage { get; init; }
}

public sealed class DayTotalPoint
{
    public string DayKey { get; init; } = string.Empty;
    public string ShortLabel { get; init; } = string.Empty;
    public long TotalSeconds { get; init; }
}
