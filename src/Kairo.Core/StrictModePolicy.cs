namespace Kairo.Core;

/// <summary>
/// Enforces one-way ("ratchet") rules during Strict Mode:
///   ALLOWED: adding apps, enabling rules, lowering daily limit, increasing wait cooldown,
///            lowering grant loop duration, increasing uninstall cooldown, extending Strict Mode.
///   BLOCKED: deleting rules, disabling rules, raising daily limit, lowering wait cooldown,
///            raising grant loop duration, disabling startup, shortening Strict Mode, uninstalling.
/// </summary>
public static class StrictModePolicy
{
    public static bool IsActive(AppSettings settings, DateTimeOffset utcNow) =>
        settings.StrictModeEndsUtc.HasValue && settings.StrictModeEndsUtc.Value > utcNow;

    public static TimeSpan GetRemaining(AppSettings settings, DateTimeOffset utcNow)
    {
        if (!IsActive(settings, utcNow))
            return TimeSpan.Zero;
        var diff = settings.StrictModeEndsUtc!.Value - utcNow;
        return diff < TimeSpan.Zero ? TimeSpan.Zero : diff;
    }

    /// <summary>
    /// Validates an edit to an existing rule under Strict Mode.
    /// Returns null if allowed, or a clear user-facing error message if blocked.
    /// </summary>
    public static string? ValidateRuleEdit(AppRule previous, AppRule candidate, bool strictModeActive)
    {
        if (!strictModeActive)
            return null;

        if (previous.Enabled && !candidate.Enabled)
            return "Strict Mode: disabling an active app rule is locked.";

        if (candidate.DailyLimitMinutes > previous.DailyLimitMinutes)
            return $"Strict Mode: daily limit cannot be raised above {previous.DailyLimitMinutes} min.";

        if (candidate.WaitMinutes < previous.WaitMinutes)
            return $"Strict Mode: wait cooldown cannot be lowered below {previous.WaitMinutes} min.";

        if (candidate.GrantMinutes > previous.GrantMinutes)
            return $"Strict Mode: grant loop duration cannot be raised above {previous.GrantMinutes} min.";

        if (previous.WarningEnabled && !candidate.WarningEnabled)
            return "Strict Mode: disabling the pre-block warning is locked.";

        return null;
    }

    /// <summary>
    /// Validates global settings changes under Strict Mode.
    /// </summary>
    public static string? ValidateGlobalDefaults(AppSettings previous, AppSettings candidate, bool strictModeActive)
    {
        if (!strictModeActive)
            return null;

        if (previous.LaunchOnStartup && !candidate.LaunchOnStartup)
            return "Strict Mode: startup launch cannot be disabled.";

        if (candidate.UninstallCooldownMinutes < previous.UninstallCooldownMinutes)
            return $"Strict Mode: uninstall wait cannot be lowered below {previous.UninstallCooldownMinutes} min.";

        if (candidate.DefaultDailyLimitMinutes > previous.DefaultDailyLimitMinutes)
            return $"Strict Mode: default daily limit cannot exceed {previous.DefaultDailyLimitMinutes} min.";

        if (candidate.DefaultWaitMinutes < previous.DefaultWaitMinutes)
            return $"Strict Mode: default wait cannot be below {previous.DefaultWaitMinutes} min.";

        if (candidate.DefaultGrantMinutes > previous.DefaultGrantMinutes)
            return $"Strict Mode: default grant cannot exceed {previous.DefaultGrantMinutes} min.";

        return null;
    }
}
