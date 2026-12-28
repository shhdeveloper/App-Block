using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Kairo.App.Services;
using Kairo.App.Windows;
using Kairo.Core;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Orientation = System.Windows.Controls.Orientation;

namespace Kairo.App;

public partial class MainWindow : Window
{
    private readonly TrackerEngine _engine;
    private readonly KairoStore _store;
    private readonly Action<WarningRequest> _previewWarning;
    private readonly Action _openUninstall;
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _scrollTimer;
    private double _scrollTargetOffset;
    private bool _isSmoothScrolling;
    private ReportRange _currentRange = ReportRange.Today;
    private ReportRange _chromeRange = ReportRange.Today;
    private List<InstalledAppInfo> _cachedUnusedApps = [];
    private int _totalInstalledCount;
    private bool _settingsLoaded;

    private static Brush BrushFromHex(string hex) =>
        new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));

    public MainWindow(
        TrackerEngine engine,
        KairoStore store,
        Action<WarningRequest> previewWarning,
        Action openUninstall)
    {
        InitializeComponent();
        _engine = engine;
        _store = store;
        _previewWarning = previewWarning;
        _openUninstall = openUninstall;
        Icon = IconGenerator.CreateWindowIcon();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uiTimer.Tick += (_, _) => RefreshLiveData();

        _scrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(14) };
        _scrollTimer.Tick += OnSmoothScrollTick;

        Loaded += (_, _) =>
        {
            LoadSettingsIntoForm();
            RefreshLiveData();
            RefreshReports();
            _uiTimer.Start();
        };
        Closed += (_, _) =>
        {
            _uiTimer.Stop();
            _scrollTimer.Stop();
        };
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
            DragMove();
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnCloseToTrayClick(object sender, RoutedEventArgs e) => Close();

    private void OnMainScrollPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (MainScrollViewer.ScrollableHeight <= 0)
            return;

        e.Handled = true;
        if (!_isSmoothScrolling)
            _scrollTargetOffset = MainScrollViewer.VerticalOffset;

        // Gentle, controlled step (much calmer than WPF's default jump).
        double step = -e.Delta * 0.42;
        _scrollTargetOffset = Math.Clamp(_scrollTargetOffset + step, 0, MainScrollViewer.ScrollableHeight);
        _isSmoothScrolling = true;
        if (!_scrollTimer.IsEnabled)
            _scrollTimer.Start();
    }

    private void OnSmoothScrollTick(object? sender, EventArgs e)
    {
        double current = MainScrollViewer.VerticalOffset;
        double diff = _scrollTargetOffset - current;
        if (Math.Abs(diff) < 0.8)
        {
            MainScrollViewer.ScrollToVerticalOffset(_scrollTargetOffset);
            _isSmoothScrolling = false;
            _scrollTimer.Stop();
            return;
        }

        double next = current + diff * 0.24;
        MainScrollViewer.ScrollToVerticalOffset(next);
    }

    private void OnMainScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_isSmoothScrolling)
            _scrollTargetOffset = e.VerticalOffset;
    }

    private void OnNavChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not System.Windows.Controls.RadioButton rb || rb.Tag is not string tag)
            return;

        // Reset scroll to top cleanly when switching tabs.
        _isSmoothScrolling = false;
        _scrollTimer.Stop();
        _scrollTargetOffset = 0;
        MainScrollViewer.ScrollToVerticalOffset(0);

        PageOverview.Visibility = tag == "overview" ? Visibility.Visible : Visibility.Collapsed;
        PageRules.Visibility = tag == "rules" ? Visibility.Visible : Visibility.Collapsed;
        PageReports.Visibility = tag == "reports" ? Visibility.Visible : Visibility.Collapsed;
        PageChrome.Visibility = tag == "chrome" ? Visibility.Visible : Visibility.Collapsed;
        PageUnused.Visibility = tag == "unused" ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;

        if (tag == "reports")
            RefreshReports();
        else if (tag == "chrome")
            RefreshChromeDomains();
        else if (tag == "unused")
            RefreshUnusedApps();
        else if (tag == "settings")
            LoadSettingsIntoForm();
        else
            RefreshLiveData();
    }

    private void RefreshLiveData()
    {
        var clock = _engine.GetClock();
        var utcNow = DateTimeOffset.UtcNow;
        var untilReset = clock.GetTimeUntilReset(utcNow);
        string dayKey = clock.GetDayKey(utcNow);

        TopDayLabel.Text = $"Iran Day · {dayKey}  ·  {clock.FormatOffsetLabel()}";
        StatusFooterClock.Text = $"Reset in {TimeFormat.Countdown(untilReset)}";
        StatusFooterZone.Text = $"{clock.FormatResetTime()} {clock.FormatOffsetLabel()}";

        var currentSettings = _engine.GetSettingsSnapshot();
        bool strictActive = StrictModePolicy.IsActive(currentSettings, utcNow);
        if (strictActive)
        {
            StatusDot.Fill = BrushFromHex("#E4A84E");
            StatusFooterTitle.Text = "Strict Mode active";
            StrictStatusPill.Background = BrushFromHex("#2A2215");
            StrictStatusPillText.Foreground = BrushFromHex("#E4A84E");
            StrictStatusPillText.Text = "Active";
            StrictActiveBanner.Visibility = Visibility.Visible;
            StrictCountdownText.Text = TimeFormat.Countdown(StrictModePolicy.GetRemaining(currentSettings, utcNow));
            var endLocal = clock.ToLocalZone(currentSettings.StrictModeEndsUtc!.Value);
            StrictEndsAtText.Text = $"Until {endLocal:MMM dd, HH:mm} IRST";
            StrictActivateButton.Content = "Extend Strict Mode";
        }
        else
        {
            StatusDot.Fill = BrushFromHex("#58B88D");
            StatusFooterTitle.Text = "Protection active";
            StrictStatusPill.Background = BrushFromHex("#1F232F");
            StrictStatusPillText.Foreground = BrushFromHex("#8D93A5");
            StrictStatusPillText.Text = "Inactive";
            StrictActiveBanner.Visibility = Visibility.Collapsed;
            StrictActivateButton.Content = "Enable Strict Mode";
        }
        OverviewResetCountdown.Text = TimeFormat.Countdown(untilReset);
        OverviewResetSub.Text = $"Daily at {clock.FormatResetTime()} {clock.FormatOffsetLabel()}";

        var todayUsage = _engine.GetTodayUsage();
        long totalSec = todayUsage.Apps.Values.Sum(a => a.ActiveSeconds);
        OverviewTotalTime.Text = TimeFormat.DurationHoursMinutes(totalSec);

        var topApps = todayUsage.Apps.Values
            .OrderByDescending(a => a.ActiveSeconds)
            .Take(5)
            .ToList();

        if (topApps.Count > 0)
        {
            OverviewTopApp.Text = topApps[0].DisplayName;
            OverviewTopAppSub.Text = TimeFormat.DurationHoursMinutes(topApps[0].ActiveSeconds) + " today";
        }
        else
        {
            OverviewTopApp.Text = "—";
            OverviewTopAppSub.Text = "No activity yet";
        }

        var snapshots = _engine.GetRuleSnapshots();
        RenderOverviewRules(snapshots);
        RenderRulesPage(snapshots);
        RenderOverviewTopApps(topApps, totalSec);

        if (PageReports.Visibility == Visibility.Visible)
            RefreshReports();
        if (PageChrome.Visibility == Visibility.Visible)
            RefreshChromeDomains();
    }

    private void RenderOverviewRules(List<RuleStatusSnapshot> snapshots)
    {
        OverviewRulesList.Children.Clear();
        if (snapshots.Count == 0)
        {
            OverviewRulesList.Children.Add(new TextBlock
            {
                Text = "No blocked apps configured yet. Click \"+ Add app\" to start.",
                Foreground = BrushFromHex("#72798C"),
                FontSize = 13,
                Margin = new Thickness(4, 6, 0, 6)
            });
            return;
        }

        foreach (var snap in snapshots)
        {
            var (badgeText, badgeBg, badgeFg, detailText, progressRatio, barColor) = DescribeStatus(snap);

            var card = new Border
            {
                Background = BrushFromHex("#151820"),
                BorderBrush = BrushFromHex("#242834"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 13, 16, 13),
                Margin = new Thickness(0, 0, 0, 9)
            };

            var stack = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = snap.Rule.DisplayName,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex("#F1F3F7")
            });
            left.Children.Add(new TextBlock
            {
                Text = detailText,
                FontSize = 11.5,
                Foreground = BrushFromHex("#8D93A5"),
                Margin = new Thickness(0, 2, 0, 0)
            });
            top.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var pill = new Border
            {
                Background = BrushFromHex(badgeBg),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 8, 0)
            };
            pill.Child = new TextBlock
            {
                Text = badgeText,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex(badgeFg)
            };
            right.Children.Add(pill);

            if (snap.Rule.Enabled && snap.State.Phase == RulePhase.Blocked)
            {
                var reqBtn = new Button
                {
                    Style = (Style)FindResource("GhostButton"),
                    Content = $"Wait {snap.Rule.WaitMinutes}m",
                    Padding = new Thickness(10, 5, 10, 5),
                    FontSize = 11.5
                };
                string id = snap.Rule.Id;
                reqBtn.Click += (_, _) => { _engine.RequestBonusWait(id); RefreshLiveData(); };
                right.Children.Add(reqBtn);
            }

            Grid.SetColumn(right, 1);
            top.Children.Add(right);
            stack.Children.Add(top);

            stack.Children.Add(CreateProportionalBar(progressRatio, barColor, "#222634", 4, new Thickness(0, 11, 0, 0)));

            card.Child = stack;
            OverviewRulesList.Children.Add(card);
        }
    }

    private static (string Badge, string Bg, string Fg, string Detail, double Ratio, string BarColor) DescribeStatus(RuleStatusSnapshot snap)
    {
        if (!snap.Rule.Enabled)
            return ("Paused", "#1F232F", "#8D93A5", $"{snap.Rule.ProcessName}.exe · rule disabled", 0, "#5F6575");

        int limitSec = Math.Max(1, snap.Rule.DailyLimitMinutes) * 60;
        return snap.State.Phase switch
        {
            RulePhase.Normal => (
                $"{TimeFormat.DurationPrecise(snap.DailyRemainingSeconds)} left",
                snap.DailyRemainingSeconds <= snap.Rule.WarningMinutesLeft * 60 ? "#2A2215" : "#152920",
                snap.DailyRemainingSeconds <= snap.Rule.WarningMinutesLeft * 60 ? "#E4A84E" : "#58B88D",
                $"Daily allowance {snap.Rule.DailyLimitMinutes}m · warn at {snap.Rule.WarningMinutesLeft}m left ({snap.Rule.WarningDurationSeconds}s)",
                snap.State.DailyUsedSeconds / (double)limitSec,
                snap.DailyRemainingSeconds <= snap.Rule.WarningMinutesLeft * 60 ? "#E4A84E" : "#7C9BFF"
            ),
            RulePhase.Blocked => (
                "Blocked",
                "#2B181B", "#E06B74",
                $"Limit reached · wait {snap.Rule.WaitMinutes}m to unlock {snap.Rule.GrantMinutes}m (loop #{snap.State.LoopCount})",
                1.0, "#E06B74"
            ),
            RulePhase.Waiting => (
                $"Wait {TimeFormat.Countdown(snap.WaitRemaining)}",
                "#2A2215", "#E4A84E",
                $"Cooldown active · unlocks {snap.Rule.GrantMinutes}m bonus loop",
                1.0 - Math.Clamp(snap.WaitRemaining.TotalSeconds / Math.Max(1, snap.Rule.WaitMinutes * 60.0), 0, 1),
                "#E4A84E"
            ),
            RulePhase.GrantActive => (
                $"Bonus {TimeFormat.DurationPrecise(snap.State.GrantRemainingSeconds)}",
                "#1B2338", "#7C9BFF",
                $"Loop #{snap.State.LoopCount} active · locks automatically when finished",
                1.0 - Math.Clamp(snap.State.GrantRemainingSeconds / Math.Max(1, snap.Rule.GrantMinutes * 60.0), 0, 1),
                "#7C9BFF"
            ),
            _ => ("Unknown", "#1F232F", "#8D93A5", "", 0, "#5F6575")
        };
    }

    private void RenderOverviewTopApps(List<AppUsageEntry> topApps, long grandTotal)
    {
        OverviewTopList.Children.Clear();
        if (topApps.Count == 0)
        {
            OverviewTopList.Children.Add(new TextBlock
            {
                Text = "Start using apps and Kairo will build your daily screen time breakdown automatically.",
                Foreground = BrushFromHex("#72798C"),
                FontSize = 12.5
            });
            return;
        }

        foreach (var app in topApps)
        {
            double pct = grandTotal > 0 ? app.ActiveSeconds * 100.0 / grandTotal : 0;
            OverviewTopList.Children.Add(CreateUsageRow(app.DisplayName, app.ProcessName, app.ActiveSeconds, pct, false));
        }
    }

    private void RenderRulesPage(List<RuleStatusSnapshot> snapshots)
    {
        RulesListPanel.Children.Clear();
        foreach (var snap in snapshots)
        {
            var r = snap.Rule;
            var card = new Border
            {
                Background = BrushFromHex("#151820"),
                BorderBrush = BrushFromHex("#242834"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(18, 15, 18, 15),
                Margin = new Thickness(0, 0, 0, 10)
            };

            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel();
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            titleRow.Children.Add(new TextBlock
            {
                Text = r.DisplayName,
                FontSize = 15.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex("#F1F3F7")
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = $"  ·  {r.ProcessName}.exe",
                FontSize = 12,
                Foreground = BrushFromHex("#6B7285"),
                VerticalAlignment = VerticalAlignment.Center
            });
            info.Children.Add(titleRow);

            string warnText = r.WarningEnabled
                ? $"Warning at {r.WarningMinutesLeft}m left ({r.WarningDurationSeconds}s toast)"
                : "Warning disabled";
            info.Children.Add(new TextBlock
            {
                Text = $"{r.DailyLimitMinutes}m daily  →  wait {r.WaitMinutes}m  →  {r.GrantMinutes}m loop   ·   {warnText}",
                FontSize = 12,
                Foreground = BrushFromHex("#8D93A5"),
                Margin = new Thickness(0, 5, 0, 0)
            });
            row.Children.Add(info);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var toggle = new System.Windows.Controls.CheckBox
            {
                Style = (Style)FindResource("ToggleSwitch"),
                IsChecked = r.Enabled,
                Margin = new Thickness(0, 0, 14, 0)
            };
            string ruleId = r.Id;
            bool strictLocked = StrictModePolicy.IsActive(_engine.GetSettingsSnapshot(), DateTimeOffset.UtcNow);
            if (strictLocked && r.Enabled)
            {
                toggle.IsEnabled = false;
                toggle.ToolTip = "Locked by Strict Mode — active rules cannot be disabled";
            }
            toggle.Click += (_, _) =>
            {
                var settings = _engine.GetSettingsSnapshot();
                if (StrictModePolicy.IsActive(settings, DateTimeOffset.UtcNow) && toggle.IsChecked != true)
                {
                    toggle.IsChecked = true;
                    return;
                }
                var target = settings.Rules.FirstOrDefault(x => x.Id == ruleId);
                if (target is not null)
                {
                    target.Enabled = toggle.IsChecked == true;
                    _engine.UpdateSettings(settings);
                    RefreshLiveData();
                }
            };
            actions.Children.Add(toggle);

            var editBtn = new Button
            {
                Style = (Style)FindResource("GhostButton"),
                Content = "Edit",
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 8, 0)
            };
            editBtn.Click += (_, _) => EditRule(r);
            actions.Children.Add(editBtn);

            var delBtn = new Button
            {
                Style = (Style)FindResource("DangerButton"),
                Content = strictLocked ? "Locked" : "Remove",
                IsEnabled = !strictLocked,
                ToolTip = strictLocked ? "Locked by Strict Mode" : "Remove app rule",
                Padding = new Thickness(12, 6, 12, 6)
            };
            delBtn.Click += (_, _) =>
            {
                var settings = _engine.GetSettingsSnapshot();
                settings.Rules.RemoveAll(x => x.Id == ruleId);
                _engine.UpdateSettings(settings);
                RefreshLiveData();
            };
            actions.Children.Add(delBtn);

            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);

            card.Child = row;
            RulesListPanel.Children.Add(card);
        }
    }

    private void OnAddRuleClick(object sender, RoutedEventArgs e)
    {
        var dlg = new AddRuleDialog(_engine.GetSettingsSnapshot()) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultRule is not null)
        {
            var settings = _engine.GetSettingsSnapshot();
            settings.Rules.Add(dlg.ResultRule);
            _engine.UpdateSettings(settings);
            RefreshLiveData();
        }
    }

    private void EditRule(AppRule rule)
    {
        var dlg = new AddRuleDialog(_engine.GetSettingsSnapshot(), rule) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.ResultRule is not null)
        {
            var settings = _engine.GetSettingsSnapshot();
            int idx = settings.Rules.FindIndex(r => r.Id == rule.Id);
            if (idx >= 0)
                settings.Rules[idx] = dlg.ResultRule;
            _engine.UpdateSettings(settings);
            RefreshLiveData();
        }
    }

    private void OnReportRangeChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not System.Windows.Controls.RadioButton rb || rb.Tag is not string tag)
            return;
        _currentRange = Enum.TryParse<ReportRange>(tag, out var parsed) ? parsed : ReportRange.Today;
        RefreshReports();
    }

    private void RefreshReports()
    {
        var records = _engine.LoadAllUsage();
        var clock = _engine.GetClock();
        var utcNow = DateTimeOffset.UtcNow;
        var rules = _engine.GetSettingsSnapshot().Rules;

        var (apps, totalSec, daysWithData) = ReportBuilder.Build(records, _currentRange, clock, utcNow, rules);
        ReportTotalTime.Text = TimeFormat.DurationHoursMinutes(totalSec);
        ReportDailyAvg.Text = daysWithData > 0 ? TimeFormat.DurationHoursMinutes(totalSec / daysWithData) : "0m";
        ReportAppCount.Text = apps.Count.ToString();

        // 7-day chart
        var series = ReportBuilder.BuildLast7DaysSeries(records, clock, utcNow);
        RenderWeeklyChart(series);

        ReportAppsList.Children.Clear();
        if (apps.Count == 0)
        {
            ReportAppsList.Children.Add(new TextBlock
            {
                Text = "No usage data recorded for this period yet.",
                Foreground = BrushFromHex("#72798C"),
                FontSize = 12.5
            });
            return;
        }

        foreach (var app in apps.Take(25))
        {
            ReportAppsList.Children.Add(CreateUsageRow(app.DisplayName, app.ProcessName, app.TotalSeconds, app.Percentage, app.IsBlockedRule));
        }
    }

    private void RenderWeeklyChart(List<DayTotalPoint> series)
    {
        WeeklyChartGrid.Children.Clear();
        WeeklyChartGrid.ColumnDefinitions.Clear();
        long maxSec = Math.Max(60, series.Max(p => p.TotalSeconds));

        for (int i = 0; i < series.Count; i++)
        {
            WeeklyChartGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var pt = series[i];
            double barHeight = Math.Max(4, 78.0 * (pt.TotalSeconds / (double)maxSec));

            var col = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            };

            col.Children.Add(new TextBlock
            {
                Text = pt.TotalSeconds > 0 ? TimeFormat.DurationShort(pt.TotalSeconds) : "",
                FontSize = 10,
                Foreground = BrushFromHex("#8D93A5"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 4)
            });

            col.Children.Add(new Border
            {
                Width = 34,
                Height = barHeight,
                CornerRadius = new CornerRadius(6, 6, 3, 3),
                Background = i == series.Count - 1 ? BrushFromHex("#7C9BFF") : BrushFromHex("#2A3248")
            });

            col.Children.Add(new TextBlock
            {
                Text = pt.ShortLabel,
                FontSize = 11,
                Foreground = i == series.Count - 1 ? BrushFromHex("#F1F3F7") : BrushFromHex("#6B7285"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0)
            });

            Grid.SetColumn(col, i);
            WeeklyChartGrid.Children.Add(col);
        }
    }

    private static UIElement CreateUsageRow(string displayName, string procName, long seconds, double pct, bool isRule)
    {
        var wrap = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(new TextBlock
        {
            Text = displayName,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = BrushFromHex("#F1F3F7")
        });
        if (isRule)
        {
            var tag = new Border
            {
                Background = BrushFromHex("#2B181B"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            tag.Child = new TextBlock
            {
                Text = "Limited",
                FontSize = 10,
                Foreground = BrushFromHex("#E06B74")
            };
            left.Children.Add(tag);
        }
        row.Children.Add(left);

        var right = new TextBlock
        {
            Text = $"{TimeFormat.DurationHoursMinutes(seconds)}  ·  {pct:0.#}%",
            FontSize = 12,
            Foreground = BrushFromHex("#9AA1B4")
        };
        Grid.SetColumn(right, 1);
        row.Children.Add(right);
        wrap.Children.Add(row);

        wrap.Children.Add(CreateProportionalBar(pct / 100.0, isRule ? "#E06B74" : "#7C9BFF", "#202432", 4, new Thickness(0, 6, 0, 0)));
        return wrap;
    }

    private static UIElement CreateProportionalBar(double ratio, string fillHex, string trackHex, double height, Thickness margin)
    {
        double clamped = Math.Clamp(ratio, 0, 1);
        var track = new Grid { Height = height, Margin = margin };
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, clamped), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1.0 - clamped), GridUnitType.Star) });

        var bg = new Border { Background = BrushFromHex(trackHex), CornerRadius = new CornerRadius(height / 2) };
        Grid.SetColumnSpan(bg, 2);
        track.Children.Add(bg);

        if (clamped > 0.002)
        {
            var fill = new Border { Background = BrushFromHex(fillHex), CornerRadius = new CornerRadius(height / 2) };
            Grid.SetColumn(fill, 0);
            track.Children.Add(fill);
        }

        return track;
    }

    private void OnChromeRangeChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not System.Windows.Controls.RadioButton rb || rb.Tag is not string tag)
            return;
        _chromeRange = Enum.TryParse<ReportRange>(tag, out var parsed) ? parsed : ReportRange.Today;
        RefreshChromeDomains();
    }

    private void RefreshChromeDomains()
    {
        var records = _engine.LoadAllUsage();
        var clock = _engine.GetClock();
        var utcNow = DateTimeOffset.UtcNow;

        var (domains, totalSec) = ReportBuilder.BuildDomainReport(records, _chromeRange, clock, utcNow);
        ChromeTotalTimeText.Text = TimeFormat.DurationHoursMinutes(totalSec);
        ChromeDomainCountText.Text = domains.Count.ToString();
        ChromeTopSiteText.Text = domains.Count > 0 ? domains[0].Domain : "—";

        ChromeDomainsList.Children.Clear();
        if (domains.Count == 0)
        {
            ChromeDomainsList.Children.Add(new TextBlock
            {
                Text = "No Chrome domain activity recorded for this period yet. Browse in Chrome while Kairo is running.",
                Foreground = BrushFromHex("#72798C"),
                FontSize = 12.5
            });
            return;
        }

        foreach (var dom in domains.Take(40))
        {
            ChromeDomainsList.Children.Add(CreateUsageRow(dom.Domain, dom.Domain, dom.TotalSeconds, dom.Percentage, false));
        }
    }

    private void OnRefreshUnusedClick(object sender, RoutedEventArgs e) => RefreshUnusedApps();

    private void OnUnusedSearchChanged(object sender, TextChangedEventArgs e)
    {
        UnusedSearchPlaceholder.Visibility = string.IsNullOrEmpty(UnusedSearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
        RenderUnusedAppsList();
    }

    private void RefreshUnusedApps()
    {
        var records = _engine.LoadAllUsage();
        var allInstalled = InstalledAppsScanner.Scan(records);
        _totalInstalledCount = allInstalled.Count;
        _cachedUnusedApps = allInstalled.Where(a => !a.IsUsed).ToList();

        long totalKb = _cachedUnusedApps.Sum(a => a.EstimatedSizeKb);
        double totalMb = totalKb / 1024.0;
        UnusedCountText.Text = _cachedUnusedApps.Count.ToString();
        UnusedSpaceText.Text = totalMb >= 1024 ? $"{totalMb / 1024.0:0.0} GB" : $"{Math.Round(totalMb):0} MB";
        TotalInstalledText.Text = _totalInstalledCount.ToString();

        RenderUnusedAppsList();
    }

    private void RenderUnusedAppsList()
    {
        UnusedAppsList.Children.Clear();
        string query = UnusedSearchBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? _cachedUnusedApps
            : _cachedUnusedApps.Where(a =>
                a.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                a.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        if (filtered.Count == 0)
        {
            UnusedAppsList.Children.Add(new TextBlock
            {
                Text = _cachedUnusedApps.Count == 0
                    ? "Great news — every installed app has recorded usage."
                    : "No unused apps match your search filter.",
                Foreground = BrushFromHex("#72798C"),
                FontSize = 13,
                Margin = new Thickness(4, 6, 0, 0)
            });
            return;
        }

        foreach (var app in filtered.Take(60))
        {
            var card = new Border
            {
                Background = BrushFromHex("#151820"),
                BorderBrush = BrushFromHex("#242834"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel();
            left.Children.Add(new TextBlock
            {
                Text = app.DisplayName,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex("#F1F3F7"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var metaParts = new List<string>();
            if (!string.IsNullOrWhiteSpace(app.Publisher)) metaParts.Add(app.Publisher);
            if (!string.IsNullOrWhiteSpace(app.Version)) metaParts.Add($"v{app.Version}");
            if (app.InstallDateLabel != "—") metaParts.Add($"Installed {app.InstallDateLabel}");
            left.Children.Add(new TextBlock
            {
                Text = metaParts.Count > 0 ? string.Join("  ·  ", metaParts) : "Desktop application",
                FontSize = 11.5,
                Foreground = BrushFromHex("#8D93A5"),
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrWhiteSpace(app.InstallLocation))
            {
                left.Children.Add(new TextBlock
                {
                    Text = app.InstallLocation,
                    FontSize = 11,
                    Foreground = BrushFromHex("#6B7285"),
                    Margin = new Thickness(0, 3, 12, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = app.InstallLocation
                });
            }
            else
            {
                left.Children.Add(new TextBlock
                {
                    Text = "Install path not listed in registry",
                    FontSize = 10.5,
                    Foreground = BrushFromHex("#555B6B"),
                    Margin = new Thickness(0, 3, 0, 0)
                });
            }
            grid.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(new TextBlock
            {
                Text = app.SizeLabel,
                FontSize = 12,
                Foreground = BrushFromHex("#9AA1B4"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            });

            var pill = new Border
            {
                Background = BrushFromHex("#2A2215"),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 10, 0)
            };
            pill.Child = new TextBlock
            {
                Text = "Never used",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = BrushFromHex("#E4A84E")
            };
            right.Children.Add(pill);

            if (!string.IsNullOrWhiteSpace(app.InstallLocation))
            {
                var openBtn = new Button
                {
                    Style = (Style)FindResource("GhostButton"),
                    Content = "Folder",
                    Padding = new Thickness(10, 5, 10, 5),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 0, 6, 0),
                    ToolTip = $"Open {app.InstallLocation}"
                };
                string folderPath = app.InstallLocation;
                openBtn.Click += (_, _) => OpenFolderInExplorer(folderPath);
                right.Children.Add(openBtn);
            }

            if (!string.IsNullOrWhiteSpace(app.UninstallString))
            {
                var uninstBtn = new Button
                {
                    Style = (Style)FindResource("GhostButton"),
                    Content = "Uninstall",
                    Padding = new Thickness(11, 5, 11, 5),
                    FontSize = 11.5
                };
                string cmd = app.UninstallString;
                uninstBtn.Click += (_, _) => LaunchExternalUninstaller(cmd);
                right.Children.Add(uninstBtn);
            }

            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            card.Child = grid;
            UnusedAppsList.Children.Add(card);
        }
    }

    private static void OpenFolderInExplorer(string folderPath)
    {
        try
        {
            if (System.IO.Directory.Exists(folderPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{folderPath}\"",
                    UseShellExecute = true
                });
            }
        }
        catch { }
    }

    private static void LaunchExternalUninstaller(string uninstallString)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {uninstallString}",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch { }
    }

    private void LoadSettingsIntoForm()
    {
        var s = _engine.GetSettingsSnapshot();
        SetResetHourBox.Text = s.DayResetHour.ToString();
        SetTzOffsetBox.Text = s.TimeZoneOffsetMinutes.ToString();
        SetIdleBox.Text = s.IdleThresholdSeconds.ToString();
        SetDefDailyBox.Text = s.DefaultDailyLimitMinutes.ToString();
        SetDefWaitBox.Text = s.DefaultWaitMinutes.ToString();
        SetDefGrantBox.Text = s.DefaultGrantMinutes.ToString();
        SetDefWarnMinBox.Text = s.DefaultWarningMinutesLeft.ToString();
        SetDefWarnSecBox.Text = s.DefaultWarningDurationSeconds.ToString();
        SetStartupToggle.IsChecked = StartupManager.IsStartupEnabled() || s.LaunchOnStartup;
        SetUninstallWaitBox.Text = s.UninstallCooldownMinutes.ToString();

        bool wdRunning = StartupManager.IsWatchdogRunning();
        bool taskInstalled = StartupManager.IsScheduledTaskInstalled();
        WatchdogStatusText.Text = wdRunning
            ? "Watchdog status: Running & protecting Kairo"
            : taskInstalled
                ? "Watchdog status: Scheduled task installed (idle)"
                : "Watchdog status: Standalone mode (run install.ps1 for full tamper protection)";
        WatchdogStatusText.Foreground = wdRunning ? BrushFromHex("#58B88D") : BrushFromHex("#8D93A5");
        _settingsLoaded = true;
    }

    private void OnStrictPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string hours)
            StrictHoursBox.Text = hours;
    }

    private void OnEnableStrictModeClick(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(StrictHoursBox.Text.Trim(), out double hours) || hours <= 0 || hours > 24 * 365)
        {
            StrictMessageText.Foreground = BrushFromHex("#E06B74");
            StrictMessageText.Text = "Enter valid hours (e.g. 1 to 8760).";
            return;
        }

        var s = _engine.GetSettingsSnapshot();
        var utcNow = DateTimeOffset.UtcNow;
        var proposedEnd = utcNow.AddHours(hours);

        // During Strict Mode, you can only extend it — never shorten it.
        if (StrictModePolicy.IsActive(s, utcNow) && proposedEnd <= s.StrictModeEndsUtc!.Value)
        {
            StrictMessageText.Foreground = BrushFromHex("#E06B74");
            StrictMessageText.Text = "Cannot shorten active Strict Mode.";
            return;
        }

        s.StrictModeEndsUtc = proposedEnd;
        _engine.UpdateSettings(s);
        StrictMessageText.Foreground = BrushFromHex("#58B88D");
        StrictMessageText.Text = $"Strict Mode locked for {hours:0.##}h.";
        RefreshLiveData();
    }

    private void OnSaveSettingsClick(object sender, RoutedEventArgs e)
    {
        if (!_settingsLoaded) return;
        var s = _engine.GetSettingsSnapshot();
        bool strictActive = StrictModePolicy.IsActive(s, DateTimeOffset.UtcNow);

        var candidate = new AppSettings
        {
            DayResetHour = int.TryParse(SetResetHourBox.Text, out int rh) ? Math.Clamp(rh, 0, 23) : s.DayResetHour,
            TimeZoneOffsetMinutes = int.TryParse(SetTzOffsetBox.Text, out int tz) ? Math.Clamp(tz, -720, 840) : s.TimeZoneOffsetMinutes,
            IdleThresholdSeconds = int.TryParse(SetIdleBox.Text, out int idle) ? Math.Clamp(idle, 15, 1800) : s.IdleThresholdSeconds,
            DefaultDailyLimitMinutes = int.TryParse(SetDefDailyBox.Text, out int dd) ? Math.Clamp(dd, 1, 1440) : s.DefaultDailyLimitMinutes,
            DefaultWaitMinutes = int.TryParse(SetDefWaitBox.Text, out int dw) ? Math.Clamp(dw, 1, 180) : s.DefaultWaitMinutes,
            DefaultGrantMinutes = int.TryParse(SetDefGrantBox.Text, out int dg) ? Math.Clamp(dg, 1, 120) : s.DefaultGrantMinutes,
            DefaultWarningMinutesLeft = int.TryParse(SetDefWarnMinBox.Text, out int dwm) ? Math.Clamp(dwm, 1, 120) : s.DefaultWarningMinutesLeft,
            DefaultWarningDurationSeconds = int.TryParse(SetDefWarnSecBox.Text, out int dws) ? Math.Clamp(dws, 2, 30) : s.DefaultWarningDurationSeconds,
            UninstallCooldownMinutes = int.TryParse(SetUninstallWaitBox.Text, out int uw) ? Math.Clamp(uw, 1, 120) : s.UninstallCooldownMinutes,
            LaunchOnStartup = SetStartupToggle.IsChecked == true
        };

        string? violation = StrictModePolicy.ValidateGlobalDefaults(s, candidate, strictActive);
        if (violation is not null)
        {
            SaveStatusText.Foreground = BrushFromHex("#E06B74");
            SaveStatusText.Text = violation;
            return;
        }

        s.DayResetHour = candidate.DayResetHour;
        s.TimeZoneOffsetMinutes = candidate.TimeZoneOffsetMinutes;
        s.IdleThresholdSeconds = candidate.IdleThresholdSeconds;
        s.DefaultDailyLimitMinutes = candidate.DefaultDailyLimitMinutes;
        s.DefaultWaitMinutes = candidate.DefaultWaitMinutes;
        s.DefaultGrantMinutes = candidate.DefaultGrantMinutes;
        s.DefaultWarningMinutesLeft = candidate.DefaultWarningMinutesLeft;
        s.DefaultWarningDurationSeconds = candidate.DefaultWarningDurationSeconds;
        s.UninstallCooldownMinutes = candidate.UninstallCooldownMinutes;
        s.LaunchOnStartup = candidate.LaunchOnStartup;
        StartupManager.SetStartupEnabled(s.LaunchOnStartup);

        string newPin = SetPinBox.Password.Trim();
        if (!string.IsNullOrEmpty(newPin))
        {
            var (hash, salt) = SecurityHelper.HashPin(newPin);
            s.ProtectionPinHash = hash;
            s.ProtectionPinSalt = salt;
            SetPinBox.Clear();
        }

        _engine.UpdateSettings(s);
        SaveStatusText.Foreground = BrushFromHex("#58B88D");
        SaveStatusText.Text = "Saved";
        RefreshLiveData();

        var clearTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        clearTimer.Tick += (_, _) => { SaveStatusText.Text = ""; clearTimer.Stop(); };
        clearTimer.Start();
    }

    private void OnPreviewWarningClick(object sender, RoutedEventArgs e)
    {
        var s = _engine.GetSettingsSnapshot();
        _previewWarning(new WarningRequest
        {
            Title = $"Telegram — {s.DefaultWarningMinutesLeft} min left",
            Message = $"Daily allowance ends soon. After {s.DefaultWarningMinutesLeft} min, you'll wait {s.DefaultWaitMinutes} min for a {s.DefaultGrantMinutes} min loop.",
            DurationSeconds = s.DefaultWarningDurationSeconds,
            IsUrgent = false
        });
    }

    private void OnUninstallClick(object sender, RoutedEventArgs e) => _openUninstall();
}
