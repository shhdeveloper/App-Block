using System.Drawing;
using System.Threading;
using System.Windows;
using Kairo.App.Services;
using Kairo.App.Windows;
using Kairo.Core;
using Forms = System.Windows.Forms;

namespace Kairo.App;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showEvent;
    private EventWaitHandle? _uninstallEvent;
    private CancellationTokenSource? _ipcCts;

    private KairoStore? _store;
    private TrackerEngine? _engine;
    private Forms.NotifyIcon? _trayIcon;
    private Icon? _trayIconGraphic;
    private MainWindow? _mainWindow;
    private readonly Dictionary<string, BlockOverlayWindow> _activeOverlays = new(StringComparer.OrdinalIgnoreCase);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool startBackground = e.Args.Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));
        bool requestUninstall = e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));

        _singleInstanceMutex = new Mutex(true, KairoPaths.AppMutexName, out bool isNewInstance);
        if (!isNewInstance)
        {
            // Signal the running instance to show dashboard or uninstall dialog.
            string targetEvent = requestUninstall ? KairoPaths.UninstallEventName : KairoPaths.ShowWindowEventName;
            try
            {
                using var evt = EventWaitHandle.OpenExisting(targetEvent);
                evt.Set();
            }
            catch { }
            Shutdown();
            return;
        }

        _store = new KairoStore();
        _engine = new TrackerEngine(_store);

        if (_engine.GetSettingsSnapshot().LaunchOnStartup)
            StartupManager.SetStartupEnabled(true);

        _engine.WarningRequested += OnWarningRequested;
        _engine.BlockOverlayRequested += OnBlockOverlayRequested;

        SetupIpcListeners();
        SetupTrayIcon();

        _engine.Start();
        KairoStore.AppendLog($"Kairo started (background={startBackground}, uninstall={requestUninstall}). Data: {KairoPaths.DataDirectory}");

        if (requestUninstall)
            ShowUninstallDialog();
        else if (!startBackground)
            ShowDashboard();
    }

    private void SetupIpcListeners()
    {
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, KairoPaths.ShowWindowEventName);
        _uninstallEvent = new EventWaitHandle(false, EventResetMode.AutoReset, KairoPaths.UninstallEventName);
        _ipcCts = new CancellationTokenSource();
        var token = _ipcCts.Token;

        _ = Task.Run(() =>
        {
            WaitHandle[] handles = [_showEvent, _uninstallEvent, token.WaitHandle];
            while (!token.IsCancellationRequested)
            {
                int idx = WaitHandle.WaitAny(handles);
                if (idx == 0)
                    Dispatcher.BeginInvoke(ShowDashboard);
                else if (idx == 1)
                    Dispatcher.BeginInvoke(ShowUninstallDialog);
                else
                    break;
            }
        }, token);
    }

    private void SetupTrayIcon()
    {
        _trayIconGraphic = IconGenerator.CreateTrayIcon();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Kairo", null, (_, _) => Dispatcher.BeginInvoke(ShowDashboard));
        menu.Items.Add("Preview 5s Warning", null, (_, _) => Dispatcher.BeginInvoke(() =>
        {
            ShowWarningToast(new WarningRequest
            {
                Title = "Telegram — 5 min left",
                Message = "Daily allowance ends soon. After 5 min, wait 5 min for a 5 min loop.",
                DurationSeconds = 5,
                IsUrgent = false
            });
        }));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Protected Uninstall...", null, (_, _) => Dispatcher.BeginInvoke(ShowUninstallDialog));

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _trayIconGraphic,
            Text = "Kairo — App Blocker & Screen Time",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(ShowDashboard);
    }

    public void ShowDashboard()
    {
        if (_engine is null || _store is null) return;

        if (_mainWindow is null)
        {
            _mainWindow = new MainWindow(_engine, _store, ShowWarningToast, ShowUninstallDialog);
            _mainWindow.Closed += (_, _) => _mainWindow = null;
        }

        if (!_mainWindow.IsVisible)
            _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    public void ShowWarningToast(WarningRequest request)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var toast = new WarningToastWindow(request);
            toast.Show();
        });
    }

    private void OnWarningRequested(WarningRequest request)
    {
        ShowWarningToast(request);
    }

    private void OnBlockOverlayRequested(AppRule rule, RuleDayState state)
    {
        if (_engine is null) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_activeOverlays.TryGetValue(rule.Id, out var existing))
            {
                existing.RefreshState();
                if (!existing.IsVisible)
                    existing.Show();
                existing.Activate();
                return;
            }

            var overlay = new BlockOverlayWindow(_engine, rule);
            _activeOverlays[rule.Id] = overlay;
            overlay.Closed += (_, _) => _activeOverlays.Remove(rule.Id);
            overlay.Show();
            overlay.Activate();
        });
    }

    public void ShowUninstallDialog()
    {
        if (_engine is null || _store is null) return;
        var dlg = new UninstallDialog(_engine, _store);
        if (dlg.ShowDialog() == true && dlg.UninstallConfirmed)
        {
            Shutdown();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _ipcCts?.Cancel();
        _showEvent?.Dispose();
        _uninstallEvent?.Dispose();
        _trayIcon?.Dispose();
        _trayIconGraphic?.Dispose();
        _engine?.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
