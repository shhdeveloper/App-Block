namespace Kairo.Core;

/// <summary>
/// Pure state machine enforcing:
///   Normal (e.g. 25 min/day) -> warning at N min left (5s toast) ->
///   Blocked -> Waiting (5 min cooldown) -> GrantActive (5 min loop) -> Blocked -> ...
/// Resets cleanly when LogicalClock transitions to the next day (default 03:00 AM IRST).
/// </summary>
public static class RuleStateMachine
{
    public static RuleDayState GetOrCreateState(RuntimeState runtime, AppRule rule, string dayKey)
    {
        if (!runtime.RuleStates.TryGetValue(rule.Id, out var state) ||
            !string.Equals(state.DayKey, dayKey, StringComparison.Ordinal))
        {
            state = new RuleDayState
            {
                RuleId = rule.Id,
                DayKey = dayKey,
                Phase = RulePhase.Normal,
                DailyUsedSeconds = 0,
                DailyWarningShown = false,
                WaitEndsUtc = null,
                GrantRemainingSeconds = 0,
                GrantWarningShown = false,
                LoopCount = 0,
                TotalBonusUsedSeconds = 0
            };
            runtime.RuleStates[rule.Id] = state;
        }
        return state;
    }

    public static RuleTickResult Advance(
        RuleDayState state,
        AppRule rule,
        bool isAppForegroundAndActive,
        bool isAppRunning,
        int elapsedSeconds,
        DateTimeOffset utcNow,
        bool showGrantExpiryWarning,
        int grantExpiryWarningSeconds)
    {
        if (!rule.Enabled)
        {
            return new RuleTickResult { State = state, ShouldBlockProcess = false };
        }

        elapsedSeconds = Math.Max(0, elapsedSeconds);
        int limitSeconds = Math.Max(1, rule.DailyLimitMinutes) * 60;
        int warningThresholdSeconds = Math.Clamp(rule.WarningMinutesLeft, 1, Math.Max(1, rule.DailyLimitMinutes)) * 60;

        WarningRequest? warning = null;
        bool shouldBlock = false;
        bool justBlocked = false;
        bool justGranted = false;

        switch (state.Phase)
        {
            case RulePhase.Normal:
                if (isAppForegroundAndActive && elapsedSeconds > 0)
                {
                    state.DailyUsedSeconds = Math.Min(limitSeconds, state.DailyUsedSeconds + elapsedSeconds);
                }

                int remaining = limitSeconds - state.DailyUsedSeconds;

                if (remaining <= 0)
                {
                    state.Phase = RulePhase.Blocked;
                    state.WaitEndsUtc = null;
                    state.GrantRemainingSeconds = 0;
                    state.GrantWarningShown = false;
                    shouldBlock = isAppRunning;
                    justBlocked = true;
                }
                else if (rule.WarningEnabled &&
                         !state.DailyWarningShown &&
                         remaining <= warningThresholdSeconds &&
                         (isAppForegroundAndActive || isAppRunning))
                {
                    state.DailyWarningShown = true;
                    int minsLeft = Math.Max(1, (int)Math.Ceiling(remaining / 60.0));
                    warning = new WarningRequest
                    {
                        RuleId = rule.Id,
                        Title = $"{rule.DisplayName} — {minsLeft} min left",
                        Message = $"Daily allowance ends soon. After {minsLeft} min, you'll wait {rule.WaitMinutes} min for {rule.GrantMinutes} min loops.",
                        DurationSeconds = Math.Clamp(rule.WarningDurationSeconds, 2, 15),
                        IsUrgent = false
                    };
                }
                break;

            case RulePhase.Blocked:
                shouldBlock = isAppRunning;
                break;

            case RulePhase.Waiting:
                if (state.WaitEndsUtc is null)
                {
                    state.Phase = RulePhase.Blocked;
                    shouldBlock = isAppRunning;
                }
                else if (utcNow >= state.WaitEndsUtc.Value)
                {
                    // Cooldown finished! Grant bonus session.
                    state.Phase = RulePhase.GrantActive;
                    state.WaitEndsUtc = null;
                    state.GrantRemainingSeconds = Math.Max(1, rule.GrantMinutes) * 60;
                    state.GrantWarningShown = false;
                    state.LoopCount++;
                    justGranted = true;
                    warning = new WarningRequest
                    {
                        RuleId = rule.Id,
                        Title = $"{rule.DisplayName} unlocked",
                        Message = $"You have {rule.GrantMinutes} min (loop #{state.LoopCount}). It will lock again when time runs out.",
                        DurationSeconds = Math.Clamp(rule.WarningDurationSeconds, 3, 10),
                        IsUrgent = false
                    };
                }
                else
                {
                    shouldBlock = isAppRunning;
                }
                break;

            case RulePhase.GrantActive:
                if (isAppForegroundAndActive && elapsedSeconds > 0)
                {
                    int deduct = Math.Min(state.GrantRemainingSeconds, elapsedSeconds);
                    state.GrantRemainingSeconds -= deduct;
                    state.TotalBonusUsedSeconds += deduct;
                }

                if (state.GrantRemainingSeconds <= 0)
                {
                    state.Phase = RulePhase.Blocked;
                    state.WaitEndsUtc = null;
                    state.GrantRemainingSeconds = 0;
                    state.GrantWarningShown = false;
                    shouldBlock = isAppRunning;
                    justBlocked = true;
                }
                else if (showGrantExpiryWarning &&
                         !state.GrantWarningShown &&
                         state.GrantRemainingSeconds <= Math.Max(15, grantExpiryWarningSeconds) &&
                         (isAppForegroundAndActive || isAppRunning))
                {
                    state.GrantWarningShown = true;
                    int secsLeft = state.GrantRemainingSeconds;
                    string label = secsLeft >= 60 ? $"{Math.Ceiling(secsLeft / 60.0)} min" : $"{secsLeft} sec";
                    warning = new WarningRequest
                    {
                        RuleId = rule.Id,
                        Title = $"{rule.DisplayName} — {label} left",
                        Message = $"Bonus loop #{state.LoopCount} is ending. Wait {rule.WaitMinutes} min to unlock another {rule.GrantMinutes} min.",
                        DurationSeconds = Math.Clamp(rule.WarningDurationSeconds, 2, 10),
                        IsUrgent = true
                    };
                }
                break;
        }

        return new RuleTickResult
        {
            State = state,
            ShouldBlockProcess = shouldBlock,
            JustTransitionedToBlocked = justBlocked,
            JustTransitionedToGrant = justGranted,
            Warning = warning
        };
    }

    public static bool TryStartWaitCooldown(RuleDayState state, AppRule rule, DateTimeOffset utcNow)
    {
        if (state.Phase != RulePhase.Blocked)
            return false;

        int waitMinutes = Math.Max(1, rule.WaitMinutes);
        state.Phase = RulePhase.Waiting;
        state.WaitEndsUtc = utcNow.AddMinutes(waitMinutes);
        return true;
    }

    public static void CancelWaitCooldown(RuleDayState state)
    {
        if (state.Phase == RulePhase.Waiting)
        {
            state.Phase = RulePhase.Blocked;
            state.WaitEndsUtc = null;
        }
    }

    public static TimeSpan GetWaitRemaining(RuleDayState state, DateTimeOffset utcNow)
    {
        if (state.Phase != RulePhase.Waiting || state.WaitEndsUtc is null)
            return TimeSpan.Zero;
        var diff = state.WaitEndsUtc.Value - utcNow;
        return diff < TimeSpan.Zero ? TimeSpan.Zero : diff;
    }

    public static int GetDailyRemainingSeconds(RuleDayState state, AppRule rule)
    {
        int limit = Math.Max(1, rule.DailyLimitMinutes) * 60;
        return Math.Max(0, limit - state.DailyUsedSeconds);
    }
}
