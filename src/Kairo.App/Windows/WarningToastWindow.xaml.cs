using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Kairo.Core;

namespace Kairo.App.Windows;

public partial class WarningToastWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly int _totalMs;
    private int _elapsedMs;
    private readonly double _fullBarWidth = 300;

    public WarningToastWindow(WarningRequest request)
    {
        InitializeComponent();

        TitleText.Text = request.Title;
        MessageText.Text = request.Message;
        int secs = Math.Clamp(request.DurationSeconds, 2, 15);
        _totalMs = secs * 1000;
        CountdownBadge.Text = $"{secs}s";

        var accent = request.IsUrgent
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(224, 107, 116))
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(228, 168, 78));
        AccentPill.Background = accent;
        ProgressFill.Background = accent;

        Loaded += OnLoaded;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += OnTick;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - ActualWidth - 10;
        Top = workArea.Bottom - ActualHeight - 10;

        Opacity = 0;
        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180));
        BeginAnimation(OpacityProperty, fadeIn);
        _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        _elapsedMs += 50;
        double ratio = Math.Clamp(1.0 - (_elapsedMs / (double)_totalMs), 0, 1);
        ProgressFill.Width = _fullBarWidth * ratio;
        int secsLeft = Math.Max(0, (int)Math.Ceiling((_totalMs - _elapsedMs) / 1000.0));
        CountdownBadge.Text = $"{secsLeft}s";

        if (_elapsedMs >= _totalMs)
        {
            _timer.Stop();
            DismissWithFade();
        }
    }

    private void DismissWithFade()
    {
        var fadeOut = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(180));
        fadeOut.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, fadeOut);
    }

    private void OnClickDismiss(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _timer.Stop();
        Close();
    }
}
