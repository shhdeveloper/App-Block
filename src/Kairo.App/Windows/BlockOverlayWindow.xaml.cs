using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Kairo.App.Services;
using Kairo.Core;

namespace Kairo.App.Windows;

public partial class BlockOverlayWindow : Window
{
    private readonly TrackerEngine _engine;
    private readonly string _ruleId;
    private readonly DispatcherTimer _uiTimer;

    public string RuleId => _ruleId;

    public BlockOverlayWindow(TrackerEngine engine, AppRule rule)
    {
        InitializeComponent();
        _engine = engine;
        _ruleId = rule.Id;

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _uiTimer.Tick += (_, _) => RefreshState();
        Loaded += (_, _) =>
        {
            RefreshState();
            _uiTimer.Start();
        };
        Closed += (_, _) => _uiTimer.Stop();
    }

    public void RefreshState()
    {
        var snap = _engine.GetRuleSnapshots().FirstOrDefault(s => s.Rule.Id == _ruleId);
        if (snap is null)
        {
            Close();
            return;
        }

        var clock = _engine.GetClock();
        AppNameText.Text = snap.Rule.DisplayName;
        ResetInfoText.Text = $"Resets at {clock.FormatResetTime()} {clock.FormatOffsetLabel()}";
        LoopInfoText.Text = snap.State.LoopCount > 0 ? $"Loop #{snap.State.LoopCount}" : "Daily limit reached";

        if (snap.State.Phase == RulePhase.Waiting)
        {
            StatusPill.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(42, 34, 21));
            StatusLabel.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(228, 168, 78));
            StatusLabel.Text = "Waiting";
            SubtitleText.Text = $"Hold on — {snap.Rule.DisplayName} unlocks after this cooldown.";

            WaitingPanel.Visibility = Visibility.Visible;
            CountdownText.Text = TimeFormat.Countdown(snap.WaitRemaining);
            WaitHintText.Text = $"Then you'll get {snap.Rule.GrantMinutes} min before it locks again.";

            double totalSec = Math.Max(1, snap.Rule.WaitMinutes * 60.0);
            double elapsed = Math.Clamp(totalSec - snap.WaitRemaining.TotalSeconds, 0, totalSec);
            WaitProgressBar.Width = 304.0 * (elapsed / totalSec);

            PrimaryActionButton.Content = "Keep waiting in background";
            SecondaryActionButton.Content = "Cancel";
        }
        else if (snap.State.Phase == RulePhase.GrantActive)
        {
            Close();
        }
        else if (snap.State.Phase == RulePhase.Normal)
        {
            Close();
        }
        else
        {
            StatusPill.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(43, 24, 27));
            StatusLabel.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(224, 107, 116));
            StatusLabel.Text = "Blocked";
            SubtitleText.Text = snap.State.LoopCount == 0
                ? $"You've used your {snap.Rule.DailyLimitMinutes} min allowance for today."
                : $"Bonus loop #{snap.State.LoopCount} has ended. Need another {snap.Rule.GrantMinutes} min?";

            WaitingPanel.Visibility = Visibility.Collapsed;
            PrimaryActionButton.Content = $"Wait {snap.Rule.WaitMinutes} min for {snap.Rule.GrantMinutes} min";
            SecondaryActionButton.Content = "Close";
        }
    }

    private void OnPrimaryActionClick(object sender, RoutedEventArgs e)
    {
        var snap = _engine.GetRuleSnapshots().FirstOrDefault(s => s.Rule.Id == _ruleId);
        if (snap is null) { Close(); return; }

        if (snap.State.Phase == RulePhase.Waiting)
        {
            Hide();
            return;
        }

        _engine.RequestBonusWait(_ruleId);
        RefreshState();
    }

    private void OnSecondaryActionClick(object sender, RoutedEventArgs e)
    {
        var snap = _engine.GetRuleSnapshots().FirstOrDefault(s => s.Rule.Id == _ruleId);
        if (snap is not null && snap.State.Phase == RulePhase.Waiting)
        {
            _engine.CancelBonusWait(_ruleId);
            RefreshState();
            return;
        }
        Close();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
