using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Kairo.App.Services;
using Kairo.Core;

namespace Kairo.App.Windows;

public partial class UninstallDialog : Window
{
    private readonly TrackerEngine _engine;
    private readonly KairoStore _store;
    private readonly DateTimeOffset _cooldownEndsUtc;
    private readonly DispatcherTimer _timer;
    private readonly bool _pinRequired;

    public bool UninstallConfirmed { get; private set; }

    public UninstallDialog(TrackerEngine engine, KairoStore store)
    {
        InitializeComponent();
        _engine = engine;
        _store = store;
        _cooldownEndsUtc = _engine.StartOrGetUninstallCooldown();
        _pinRequired = SecurityHelper.IsPinConfigured(_engine.GetSettingsSnapshot());

        if (_pinRequired)
            PinSection.Visibility = Visibility.Visible;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => UpdateState();
        Loaded += (_, _) => { UpdateState(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    private void UpdateState()
    {
        var settings = _engine.GetSettingsSnapshot();
        var utcNow = DateTimeOffset.UtcNow;
        bool strictActive = StrictModePolicy.IsActive(settings, utcNow);

        if (strictActive)
        {
            var strictLeft = StrictModePolicy.GetRemaining(settings, utcNow);
            CooldownLabel.Text = "Locked by Strict Mode — remaining";
            CooldownTimerText.Text = TimeFormat.Countdown(strictLeft);
            CooldownTimerText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(224, 107, 116));
            UninstallButton.IsEnabled = false;
            return;
        }

        var remaining = _cooldownEndsUtc - utcNow;
        bool cooldownDone = remaining <= TimeSpan.Zero;

        if (cooldownDone)
        {
            CooldownLabel.Text = "Cooling-off complete";
            CooldownTimerText.Text = "Ready";
            CooldownTimerText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(88, 184, 141));
        }
        else
        {
            CooldownLabel.Text = "Cooling-off period remaining";
            CooldownTimerText.Text = TimeFormat.Countdown(remaining);
            CooldownTimerText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(228, 168, 78));
        }

        bool phraseOk = string.Equals(PhraseBox.Text.Trim(), "REMOVE KAIRO", StringComparison.Ordinal);
        UninstallButton.IsEnabled = cooldownDone && phraseOk;
    }

    private void OnInputChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        UpdateState();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _engine.ResetUninstallCooldown();
        DialogResult = false;
        Close();
    }

    private void OnUninstallClick(object sender, RoutedEventArgs e)
    {
        var settings = _engine.GetSettingsSnapshot();
        if (_pinRequired && !SecurityHelper.VerifyPin(PinBox.Password, settings.ProtectionPinHash, settings.ProtectionPinSalt))
        {
            ErrorText.Text = "Incorrect protection PIN.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        // Authorize watchdog & app shutdown cleanly.
        _store.WriteUnlockToken(TimeSpan.FromMinutes(10), "user_uninstall");
        StartupManager.SetStartupEnabled(false);
        _engine.ResetUninstallCooldown();

        // Trigger uninstall script if installed under a directory containing uninstall.ps1.
        string uninstallScript = Path.Combine(AppContext.BaseDirectory, "uninstall.ps1");
        if (File.Exists(uninstallScript))
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{uninstallScript}\" -Authorized",
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                KairoStore.AppendLog($"Failed to launch uninstall.ps1: {ex.Message}");
            }
        }

        UninstallConfirmed = true;
        DialogResult = true;
        Close();
    }
}
