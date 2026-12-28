using System.Diagnostics;
using Kairo.Core;
using Microsoft.Win32;

namespace Kairo.App.Services;

public sealed class RuleStatusSnapshot
{
    public required AppRule Rule { get; init; }
    public required RuleDayState State { get; init; }
    public int DailyRemainingSeconds { get; init; }
    public TimeSpan WaitRemaining { get; init; }
    public bool IsRunning { get; init; }
}

public sealed class TrackerEngine : IDisposable
{
    private readonly KairoStore _store;
    private readonly ChromeDomainTracker _chromeTracker = new();
    private readonly object _sync = new();
    private readonly Dictionary<string, int> _lastRuleLimits = new(StringComparer.OrdinalIgnoreCase);
    private System.Threading.Timer? _timer;
    private AppSettings _settings;
    private RuntimeState _runtimeState;
    private DailyUsageRecord _todayUsage;
    private LogicalClock _clock;
    private DateTimeOffset _lastTickUtc;
    private DateTimeOffset? _suspendedAtUtc;
    private volatile bool _isSystemSuspended;
    private volatile bool _isSessionLocked;
    private int _ticksSinceSave;
    private bool _disposed;

    public event Action<WarningRequest>? WarningRequested;
    public event Action<AppRule, RuleDayState>? BlockOverlayRequested;
    public event Action? StateUpdated;

    public TrackerEngine(KairoStore store)
    {
        _store = store;
        _settings = _store.LoadSettings();
        foreach (var r in _settings.Rules)
            _lastRuleLimits[r.Id] = r.DailyLimitMinutes;
        _clock = LogicalClock.FromSettings(_settings);
        _runtimeState = _store.LoadState();
        string todayKey = _clock.GetDayKey(DateTimeOffset.UtcNow);
        _runtimeState.CurrentDayKey = todayKey;
        _todayUsage = _store.LoadDailyUsage(todayKey);
        _lastTickUtc = DateTimeOffset.UtcNow;
    }

    public AppSettings GetSettingsSnapshot()
    {
        lock (_sync)
        {
            return _settings;
        }
    }

    public LogicalClock GetClock()
    {
        lock (_sync)
        {
            return _clock;
        }
    }

    public RuntimeState GetRuntimeState()
    {
        lock (_sync)
        {
            return _runtimeState;
        }
    }

    public List<RuleStatusSnapshot> GetRuleSnapshots()
    {
        lock (_sync)
        {
            var utcNow = DateTimeOffset.UtcNow;
            string dayKey = _clock.GetDayKey(utcNow);
            var running = GetRunningProcessNames();
            var list = new List<RuleStatusSnapshot>(_settings.Rules.Count);
            foreach (var rule in _settings.Rules)
            {
                var st = RuleStateMachine.GetOrCreateState(_runtimeState, rule, dayKey);
                list.Add(new RuleStatusSnapshot
                {
                    Rule = rule,
                    State = st,
                    DailyRemainingSeconds = RuleStateMachine.GetDailyRemainingSeconds(st, rule),
                    WaitRemaining = RuleStateMachine.GetWaitRemaining(st, utcNow),
                    IsRunning = running.Contains(rule.NormalizedProcessName)
                });
            }
            return list;
        }
    }

    public DailyUsageRecord GetTodayUsage()
    {
        lock (_sync)
        {
            return _todayUsage;
        }
    }

    public List<DailyUsageRecord> LoadAllUsage(int? maxDays = null) =>
        _store.LoadAllUsageRecords(maxDays);

    public void UpdateSettings(AppSettings updated)
    {
        lock (_sync)
        {
            var utcNow = DateTimeOffset.UtcNow;

            _settings = updated;
            _clock = LogicalClock.FromSettings(updated);
            string dayKey = _clock.GetDayKey(utcNow);
            if (!string.Equals(_todayUsage.DayKey, dayKey, StringComparison.Ordinal))
            {
                _store.SaveDailyUsage(_todayUsage);
                _todayUsage = _store.LoadDailyUsage(dayKey);
                _runtimeState.CurrentDayKey = dayKey;
            }

            // Reconcile active rule states so edited timer values take effect immediately.
            var activeRuleIds = new HashSet<string>(updated.Rules.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
            foreach (var oldId in _runtimeState.RuleStates.Keys.Where(k => !activeRuleIds.Contains(k)).ToList())
                _runtimeState.RuleStates.Remove(oldId);

            foreach (var rule in updated.Rules)
            {
                var st = RuleStateMachine.GetOrCreateState(_runtimeState, rule, dayKey);
                int newLimitSec = Math.Max(1, rule.DailyLimitMinutes) * 60;
                int newWarnSec = Math.Clamp(rule.WarningMinutesLeft, 1, Math.Max(1, rule.DailyLimitMinutes)) * 60;
                int prevLimitMin = _lastRuleLimits.TryGetValue(rule.Id, out var prevVal) ? prevVal : rule.DailyLimitMinutes;
                int remaining = newLimitSec - st.DailyUsedSeconds;

                if (st.Phase == RulePhase.Normal)
                {
                    if (remaining <= 0)
                    {
                        st.Phase = RulePhase.Blocked;
                        st.WaitEndsUtc = null;
                        st.GrantRemainingSeconds = 0;
                    }
                    else if (remaining > newWarnSec)
                    {
                        st.DailyWarningShown = false;
                    }
                }
                else if (st.Phase is RulePhase.Blocked or RulePhase.Waiting)
                {
                    // If user raised DailyLimitMinutes above already-used time, unlock back to Normal immediately.
                    if (rule.DailyLimitMinutes > prevLimitMin && remaining > 0)
                    {
                        st.Phase = RulePhase.Normal;
                        st.WaitEndsUtc = null;
                        st.GrantRemainingSeconds = 0;
                        st.GrantWarningShown = false;
                        st.DailyWarningShown = remaining <= newWarnSec;
                    }
                    else if (st.Phase == RulePhase.Waiting && st.WaitEndsUtc.HasValue)
                    {
                        var maxWaitEnd = utcNow.AddMinutes(Math.Max(1, rule.WaitMinutes));
                        if (st.WaitEndsUtc.Value > maxWaitEnd)
                            st.WaitEndsUtc = maxWaitEnd;
                    }
                }
                else if (st.Phase == RulePhase.GrantActive)
                {
                    int maxGrantSec = Math.Max(1, rule.GrantMinutes) * 60;
                    if (st.GrantRemainingSeconds > maxGrantSec)
                        st.GrantRemainingSeconds = maxGrantSec;
                }
            }

            _lastRuleLimits.Clear();
            foreach (var r in updated.Rules)
                _lastRuleLimits[r.Id] = r.DailyLimitMinutes;

            _store.SaveSettings(_settings);
            _store.SaveState(_runtimeState);
        }
        StateUpdated?.Invoke();
    }

    public bool RequestBonusWait(string ruleId)
    {
        bool started;
        lock (_sync)
        {
            var rule = _settings.Rules.FirstOrDefault(r => r.Id == ruleId);
            if (rule is null) return false;
            string dayKey = _clock.GetDayKey(DateTimeOffset.UtcNow);
            var st = RuleStateMachine.GetOrCreateState(_runtimeState, rule, dayKey);
            started = RuleStateMachine.TryStartWaitCooldown(st, rule, DateTimeOffset.UtcNow);
            if (started)
                _store.SaveState(_runtimeState);
        }
        if (started)
            StateUpdated?.Invoke();
        return started;
    }

    public void CancelBonusWait(string ruleId)
    {
        lock (_sync)
        {
            var rule = _settings.Rules.FirstOrDefault(r => r.Id == ruleId);
            if (rule is null) return;
            string dayKey = _clock.GetDayKey(DateTimeOffset.UtcNow);
            var st = RuleStateMachine.GetOrCreateState(_runtimeState, rule, dayKey);
            RuleStateMachine.CancelWaitCooldown(st);
            _store.SaveState(_runtimeState);
        }
        StateUpdated?.Invoke();
    }

    public DateTimeOffset StartOrGetUninstallCooldown()
    {
        lock (_sync)
        {
            var now = DateTimeOffset.UtcNow;
            if (_runtimeState.UninstallCooldownEndsUtc is null || _runtimeState.UninstallCooldownEndsUtc < now.AddMinutes(-1))
            {
                int mins = Math.Max(1, _settings.UninstallCooldownMinutes);
                _runtimeState.UninstallCooldownEndsUtc = now.AddMinutes(mins);
                _store.SaveState(_runtimeState);
            }
            return _runtimeState.UninstallCooldownEndsUtc.Value;
        }
    }

    public void ResetUninstallCooldown()
    {
        lock (_sync)
        {
            _runtimeState.UninstallCooldownEndsUtc = null;
            _store.SaveState(_runtimeState);
        }
    }

    public void Start()
    {
        _lastTickUtc = DateTimeOffset.UtcNow;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        _timer = new System.Threading.Timer(OnTick, null, 250, Math.Max(500, _settings.PollIntervalMs));
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        lock (_sync)
        {
            if (_disposed) return;
            var now = DateTimeOffset.UtcNow;

            if (e.Mode == PowerModes.Suspend)
            {
                _isSystemSuspended = true;
                _suspendedAtUtc = now;
                _store.SaveState(_runtimeState);
                _store.SaveDailyUsage(_todayUsage);
                KairoStore.AppendLog("System suspending — pausing timers & usage tracking.");
            }
            else if (e.Mode == PowerModes.Resume)
            {
                if (_suspendedAtUtc.HasValue)
                {
                    var slept = now - _suspendedAtUtc.Value;
                    if (slept > TimeSpan.Zero)
                        ExtendActiveCooldownsBySleep(slept);
                }
                _suspendedAtUtc = null;
                _isSystemSuspended = false;
                _lastTickUtc = now;
                _store.SaveState(_runtimeState);
                KairoStore.AppendLog("System resumed — sleep duration excluded from all timers.");
            }
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
            _isSessionLocked = true;
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            _isSessionLocked = false;
            lock (_sync) { _lastTickUtc = DateTimeOffset.UtcNow; }
        }
    }

    private void ExtendActiveCooldownsBySleep(TimeSpan sleptDuration)
    {
        if (sleptDuration <= TimeSpan.Zero) return;

        foreach (var st in _runtimeState.RuleStates.Values)
        {
            if (st.Phase == RulePhase.Waiting && st.WaitEndsUtc.HasValue)
                st.WaitEndsUtc = st.WaitEndsUtc.Value.Add(sleptDuration);
        }

        if (_runtimeState.UninstallCooldownEndsUtc.HasValue)
        {
            _runtimeState.UninstallCooldownEndsUtc = _runtimeState.UninstallCooldownEndsUtc.Value.Add(sleptDuration);
        }

        KairoStore.AppendLog($"Excluded {TimeFormat.Countdown(sleptDuration)} of sleep time from active cooldowns.");
    }

    private void OnTick(object? _)
    {
        var pendingWarnings = new List<WarningRequest>();
        var pendingBlocks = new List<(AppRule Rule, RuleDayState State)>();
        bool shouldNotifyUi = false;

        lock (_sync)
        {
            if (_disposed || _isSystemSuspended) return;

            var utcNow = DateTimeOffset.UtcNow;
            var rawGap = utcNow - _lastTickUtc;
            _lastTickUtc = utcNow;

            // Detect Modern Standby / silent sleep / hibernate gaps (> 5s between 1s ticks).
            if (rawGap.TotalSeconds > 5)
            {
                ExtendActiveCooldownsBySleep(rawGap);
                _store.SaveState(_runtimeState);
                StateUpdated?.Invoke();
                return;
            }

            int elapsed = (int)Math.Round(rawGap.TotalSeconds);
            if (elapsed <= 0) elapsed = 1;

            string dayKey = _clock.GetDayKey(utcNow);
            if (!string.Equals(_todayUsage.DayKey, dayKey, StringComparison.Ordinal))
            {
                // Logical day rolled over (e.g., 03:00 AM IRST)!
                _store.SaveDailyUsage(_todayUsage);
                _todayUsage = _store.LoadDailyUsage(dayKey);
                _runtimeState.CurrentDayKey = dayKey;
                _runtimeState.RuleStates.Clear();
                _store.SaveState(_runtimeState);
                shouldNotifyUi = true;
                KairoStore.AppendLog($"Logical day rolled over to {dayKey}");
            }

            bool isUserActive = !_isSessionLocked && NativeMethods.GetIdleDuration().TotalSeconds < Math.Max(15, _settings.IdleThresholdSeconds);
            var fg = isUserActive ? NativeMethods.GetForegroundProcessInfo() : null;
            string? fgNormalized = fg is not null && !NativeMethods.IsIgnoredSystemProcess(fg.Value.ProcessName)
                ? AppRule.NormalizeProcessName(fg.Value.ProcessName)
                : null;

            // Track foreground usage for ALL user apps.
            if (fg is not null && fgNormalized is not null)
            {
                var localNow = _clock.ToLocalZone(utcNow);
                if (!_todayUsage.Apps.TryGetValue(fgNormalized, out var entry))
                {
                    entry = new AppUsageEntry
                    {
                        ProcessName = fgNormalized,
                        DisplayName = fg.Value.DisplayName,
                        ActiveSeconds = 0,
                        HourlySeconds = new int[24]
                    };
                    _todayUsage.Apps[fgNormalized] = entry;
                }
                else if (string.IsNullOrWhiteSpace(entry.DisplayName) && !string.IsNullOrWhiteSpace(fg.Value.DisplayName))
                {
                    entry.DisplayName = fg.Value.DisplayName;
                }

                entry.ActiveSeconds += elapsed;
                entry.HourlySeconds[localNow.Hour] += elapsed;

                // Track Chrome general domain (e.g. youtube.com) — never full URL, never during sleep/idle/lock.
                if (fgNormalized.Equals("chrome", StringComparison.OrdinalIgnoreCase))
                {
                    string? domain = _chromeTracker.GetActiveDomain();
                    if (!string.IsNullOrEmpty(domain))
                    {
                        _todayUsage.ChromeDomains ??= new(StringComparer.OrdinalIgnoreCase);
                        if (!_todayUsage.ChromeDomains.TryGetValue(domain, out var domEntry))
                        {
                            domEntry = new DomainUsageEntry
                            {
                                Domain = domain,
                                ActiveSeconds = 0,
                                HourlySeconds = new int[24]
                            };
                            _todayUsage.ChromeDomains[domain] = domEntry;
                        }
                        domEntry.ActiveSeconds += elapsed;
                        domEntry.HourlySeconds[localNow.Hour] += elapsed;
                    }
                }
            }

            // Evaluate every blocking rule.
            var runningSet = GetRunningProcessNames();
            bool dirtyState = false;

            foreach (var rule in _settings.Rules)
            {
                string norm = rule.NormalizedProcessName;
                var state = RuleStateMachine.GetOrCreateState(_runtimeState, rule, dayKey);
                bool isFg = string.Equals(fgNormalized, norm, StringComparison.OrdinalIgnoreCase);
                bool isRunning = runningSet.Contains(norm);

                var prevPhase = state.Phase;
                var result = RuleStateMachine.Advance(
                    state,
                    rule,
                    isFg,
                    isRunning,
                    elapsed,
                    utcNow,
                    _settings.ShowGrantExpiryWarning,
                    _settings.GrantExpiryWarningSeconds);

                if (result.State.Phase != prevPhase || isFg)
                    dirtyState = true;

                if (result.Warning is not null)
                    pendingWarnings.Add(result.Warning);

                if (result.ShouldBlockProcess)
                {
                    bool killed = TerminateProcesses(rule.NormalizedProcessName);
                    if (killed || result.JustTransitionedToBlocked)
                    {
                        pendingBlocks.Add((rule, CloneState(state)));
                        dirtyState = true;
                    }
                }
            }

            _ticksSinceSave++;
            if (dirtyState || _ticksSinceSave >= 15)
            {
                _store.SaveState(_runtimeState);
                _store.SaveDailyUsage(_todayUsage);
                _ticksSinceSave = 0;
            }

            shouldNotifyUi = true;
        }

        foreach (var w in pendingWarnings)
            WarningRequested?.Invoke(w);

        foreach (var (rule, st) in pendingBlocks)
            BlockOverlayRequested?.Invoke(rule, st);

        if (shouldNotifyUi)
            StateUpdated?.Invoke();
    }

    private static RuleDayState CloneState(RuleDayState s) => new()
    {
        RuleId = s.RuleId,
        DayKey = s.DayKey,
        Phase = s.Phase,
        DailyUsedSeconds = s.DailyUsedSeconds,
        DailyWarningShown = s.DailyWarningShown,
        WaitEndsUtc = s.WaitEndsUtc,
        GrantRemainingSeconds = s.GrantRemainingSeconds,
        GrantWarningShown = s.GrantWarningShown,
        LoopCount = s.LoopCount,
        TotalBonusUsedSeconds = s.TotalBonusUsedSeconds
    };

    private static HashSet<string> GetRunningProcessNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(p.ProcessName))
                    set.Add(AppRule.NormalizeProcessName(p.ProcessName));
            }
            catch { }
            finally
            {
                p.Dispose();
            }
        }
        return set;
    }

    private static bool TerminateProcesses(string normalizedName)
    {
        bool closedAny = false;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (AppRule.NormalizeProcessName(p.ProcessName) != normalizedName)
                    continue;

                if (p.Id == Environment.ProcessId)
                    continue;

                if (!p.HasExited)
                {
                    // Close politely first; if still alive immediately kill so blocked apps stay blocked.
                    p.Kill(entireProcessTree: true);
                    closedAny = true;
                }
            }
            catch { }
            finally
            {
                p.Dispose();
            }
        }
        return closedAny;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            _timer?.Dispose();
            _store.SaveState(_runtimeState);
            _store.SaveDailyUsage(_todayUsage);
        }
    }
}
