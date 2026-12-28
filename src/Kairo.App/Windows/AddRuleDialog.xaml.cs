using System.IO;
using System.Windows;
using Kairo.App.Services;
using Kairo.Core;
using Microsoft.Win32;

namespace Kairo.App.Windows;

public partial class AddRuleDialog : Window
{
    private readonly AppRule? _editingRule;
    private readonly List<(string ProcessName, string DisplayName)> _runningApps;
    private readonly bool _strictActive;

    public AppRule? ResultRule { get; private set; }

    public AddRuleDialog(AppSettings defaults, AppRule? editingRule = null)
    {
        InitializeComponent();
        _editingRule = editingRule;
        _strictActive = StrictModePolicy.IsActive(defaults, DateTimeOffset.UtcNow);
        _runningApps = NativeMethods.GetRunningUserApps();

        if (_strictActive && _editingRule is not null)
        {
            StrictBanner.Visibility = Visibility.Visible;
            StrictBannerText.Text = $"Strict Mode active — daily limit max {_editingRule.DailyLimitMinutes}m, wait min {_editingRule.WaitMinutes}m, grant max {_editingRule.GrantMinutes}m.";
        }

        RunningAppsCombo.ItemsSource = _runningApps.Select(a => $"{a.DisplayName}  ({a.ProcessName})").ToList();

        if (editingRule is not null)
        {
            HeadingText.Text = "Edit app rule";
            DisplayNameBox.Text = editingRule.DisplayName;
            ProcessNameBox.Text = editingRule.ProcessName;
            DailyLimitBox.Text = editingRule.DailyLimitMinutes.ToString();
            WaitMinutesBox.Text = editingRule.WaitMinutes.ToString();
            GrantMinutesBox.Text = editingRule.GrantMinutes.ToString();
            WarningToggle.IsChecked = editingRule.WarningEnabled;
            WarnMinBox.Text = editingRule.WarningMinutesLeft.ToString();
            WarnSecBox.Text = editingRule.WarningDurationSeconds.ToString();
        }
        else
        {
            DailyLimitBox.Text = defaults.DefaultDailyLimitMinutes.ToString();
            WaitMinutesBox.Text = defaults.DefaultWaitMinutes.ToString();
            GrantMinutesBox.Text = defaults.DefaultGrantMinutes.ToString();
            WarnMinBox.Text = defaults.DefaultWarningMinutesLeft.ToString();
            WarnSecBox.Text = defaults.DefaultWarningDurationSeconds.ToString();
        }
    }

    private void OnRunningAppSelected(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        int idx = RunningAppsCombo.SelectedIndex;
        if (idx >= 0 && idx < _runningApps.Count)
        {
            DisplayNameBox.Text = _runningApps[idx].DisplayName;
            ProcessNameBox.Text = _runningApps[idx].ProcessName;
        }
    }

    private void OnBrowseExeClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Executables (*.exe)|*.exe",
            Title = "Select application executable"
        };
        if (dlg.ShowDialog(this) == true)
        {
            string name = Path.GetFileNameWithoutExtension(dlg.FileName);
            ProcessNameBox.Text = name;
            if (string.IsNullOrWhiteSpace(DisplayNameBox.Text))
                DisplayNameBox.Text = name;
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        string proc = AppRule.NormalizeProcessName(ProcessNameBox.Text);
        if (string.IsNullOrWhiteSpace(proc))
        {
            ShowError("Please enter or pick a valid process name.");
            return;
        }

        if (!int.TryParse(DailyLimitBox.Text, out int daily) || daily < 1 || daily > 1440)
        {
            ShowError("Daily limit must be between 1 and 1440 minutes.");
            return;
        }
        if (!int.TryParse(WaitMinutesBox.Text, out int wait) || wait < 1 || wait > 180)
        {
            ShowError("Wait cooldown must be between 1 and 180 minutes.");
            return;
        }
        if (!int.TryParse(GrantMinutesBox.Text, out int grant) || grant < 1 || grant > 120)
        {
            ShowError("Grant loop duration must be between 1 and 120 minutes.");
            return;
        }
        bool warnEnabled = WarningToggle.IsChecked == true;
        int warnMin = 1;
        int warnSec = 5;

        if (warnEnabled)
        {
            if (!int.TryParse(WarnMinBox.Text, out warnMin) || warnMin < 1 || warnMin > 1440)
            {
                ShowError("Warning threshold must be at least 1 minute.");
                return;
            }
            // Automatically cap warning threshold to the daily limit so short test limits (e.g. 1 min) save cleanly.
            if (warnMin > daily)
            {
                warnMin = daily;
                WarnMinBox.Text = warnMin.ToString();
            }

            if (!int.TryParse(WarnSecBox.Text, out warnSec) || warnSec < 2 || warnSec > 30)
            {
                ShowError("Toast duration must be between 2 and 30 seconds.");
                return;
            }
        }

        if (_editingRule is not null && _strictActive)
        {
            var candidateCheck = new AppRule
            {
                Id = _editingRule.Id,
                DisplayName = string.IsNullOrWhiteSpace(DisplayNameBox.Text) ? proc : DisplayNameBox.Text.Trim(),
                ProcessName = proc,
                Enabled = _editingRule.Enabled,
                DailyLimitMinutes = daily,
                WaitMinutes = wait,
                GrantMinutes = grant,
                WarningEnabled = warnEnabled,
                WarningMinutesLeft = warnMin,
                WarningDurationSeconds = warnSec
            };
            string? violation = StrictModePolicy.ValidateRuleEdit(_editingRule, candidateCheck, strictModeActive: true);
            if (violation is not null)
            {
                ShowError(violation);
                return;
            }
        }

        string display = string.IsNullOrWhiteSpace(DisplayNameBox.Text) ? proc : DisplayNameBox.Text.Trim();

        ResultRule = _editingRule is not null
            ? new AppRule
            {
                Id = _editingRule.Id,
                DisplayName = display,
                ProcessName = proc,
                Enabled = _editingRule.Enabled,
                DailyLimitMinutes = daily,
                WaitMinutes = wait,
                GrantMinutes = grant,
                WarningEnabled = WarningToggle.IsChecked == true,
                WarningMinutesLeft = warnMin,
                WarningDurationSeconds = warnSec
            }
            : new AppRule
            {
                DisplayName = display,
                ProcessName = proc,
                Enabled = true,
                DailyLimitMinutes = daily,
                WaitMinutes = wait,
                GrantMinutes = grant,
                WarningEnabled = WarningToggle.IsChecked == true,
                WarningMinutesLeft = warnMin,
                WarningDurationSeconds = warnSec
            };

        DialogResult = true;
        Close();
    }

    private void ShowError(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
