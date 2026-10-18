using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using ZapretGui.Controls;
using ZapretGui.Core;

namespace ZapretGui.Views;

/// <summary>
/// «Панель»: силовой диск, осциллограф пакетов, метрики процесса и службы,
/// быстрые переключатели и проверка доступа.
/// </summary>
public partial class DashboardView : System.Windows.Controls.UserControl
{
    // Порог одноколоночной раскладки с гистерезисом: без него страница
    // дребезжала бы на ширине ровно 900.

    private TrafficMonitor? _traffic;
    private bool _syncing;
    private bool _narrow;   // соответствует разметке: при старте две колонки

    public DashboardView()
    {
        InitializeComponent();

        _syncing = true;
        AutoStartToggle.IsChecked = AppSettings.Current.AutoStartBypass;
        _syncing = false;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>«strategies» | «diagnostics» | «logs» | «settings».</summary>
    public event EventHandler<string>? NavigationRequested;

    // ---------- жизненный цикл ----------

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _syncing = true;
        AutoStartToggle.IsChecked = AppSettings.Current.AutoStartBypass;
        _syncing = false;

        // Подписка снимается в Unloaded: страница переживает переключения нав-рейла.
        if (_traffic is null)
        {
            _traffic = AppState.Instance.Traffic;
            _traffic.Sampled += OnTrafficSampled;
        }

        UpdateResponsiveLayout(BodyScroll.ActualWidth, BodyScroll.ActualHeight);
        RedrawScope();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_traffic is not null)
        {
            _traffic.Sampled -= OnTrafficSampled;
            _traffic = null;
        }
    }

    // ---------- отзывчивая раскладка ----------

    private void OnBodyScrollSizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateResponsiveLayout(e.NewSize.Width, e.NewSize.Height);

    private void OnAsideScrollSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_narrow) Aside.MinHeight = Floor(e.NewSize.Height);
    }

    private void UpdateResponsiveLayout(double width, double height)
    {
        _narrow = DashboardLayout.Apply(this, width, height, _narrow);
    }

    /// <summary>Округление вниз с запасом в 1 DIP: иначе subpixel-остаток рождает лишнюю полосу прокрутки.</summary>
    private static double Floor(double value) => Math.Max(0, Math.Floor(value) - 1);

    // ---------- осциллограф ----------

    private void OnTrafficSampled(object? sender, EventArgs e) { RedrawScope();GraphCursor.Refresh(); }

    private void OnScopeSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Border.ClipToBounds в WPF остаётся прямоугольным даже при CornerRadius.
        // Отдельная геометрия обрезает сетку, заливку, линию и подпись одним радиусом.
        double radius = ScopeFrame.CornerRadius.TopLeft;
        var clip = new RectangleGeometry(
            new Rect(0, 0, e.NewSize.Width, e.NewSize.Height),
            radius,
            radius);
        clip.Freeze();
        ScopeContent.Clip = clip;

        RedrawScope();
    }

    /// <summary>
    /// Полная перестройка кривой раз в 500 мс по событию TrafficMonitor.Sampled.
    /// 240 точек на выборку — дешевле, чем держать сдвигаемую геометрию на Rendering.
    /// </summary>
    private void RedrawScope()
    {
        double w = ScopeCanvas.ActualWidth;
        double h = ScopeCanvas.ActualHeight;
        if (w < 8 || h < 8) return;

        var traffic = _traffic ?? AppState.Instance.Traffic;
        var samples = traffic.Samples;
        int n = samples.Count;
        if (n < 2) { ScopeDot.Visibility = Visibility.Collapsed; return; }

        double peak = traffic.PeakPackets;
        if (peak < 1) peak = 1;

        const double topInset = 22;              // место под микроподписью «ПАКЕТОВ / С»
        double baseline = h - 1;                 // базовая линия внизу
        double span = Math.Max(1, baseline - topInset);
        double step = (w-6) / (n - 1);

        var trace = new StreamGeometry();
        var fill = new StreamGeometry();
        double lastX = 0, lastY = baseline;

        using (var tc = trace.Open())
        using (var fc = fill.Open())
        {
            fc.BeginFigure(new Point(0, baseline), true, true);

            for (int i = 0; i < n; i++)
            {
                double x = 3+i * step;
                double y = baseline - Math.Clamp(samples[i] / peak, 0, 1) * span;

                if (i == 0) tc.BeginFigure(new Point(x, y), false, false);
                else tc.LineTo(new Point(x, y), true, false);

                fc.LineTo(new Point(x, y), false, false);
                lastX = x;
                lastY = y;
            }

            fc.LineTo(new Point(lastX, baseline), false, false);
        }

        trace.Freeze();
        fill.Freeze();

        ScopeTrace.Data = trace;
        ScopeFill.Data = fill;

        Canvas.SetLeft(ScopeDot, Math.Min(lastX, w - 3) - 3);
        Canvas.SetTop(ScopeDot, lastY - 3);
        ScopeDot.Visibility = Visibility.Visible;
    }

    // ---------- силовой диск ----------

    private void OnDialActivated(object sender, EventArgs e) => Toggle();

    private void OnDialDeactivated(object sender, EventArgs e) => Toggle();

    private static void Toggle()
    {
        var command = AppState.Instance.ToggleBypassCommand;
        if (command.CanExecute(null)) command.Execute(null);
    }

    // ---------- навигация ----------

    private void OnStrategyChipClick(object sender, RoutedEventArgs e)
        => NavigationRequested?.Invoke(this, "strategies");
    private async void OnApplicationsClick(object sender,RoutedEventArgs e)
        => await ApplicationScopeEditor.EditAsync(Window.GetWindow(this),AppState.Instance);

    private void OnOpenLogClick(object sender, RoutedEventArgs e)
        => NavigationRequested?.Invoke(this, "logs");

    private async void OnDownloadUpdateClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow window)
            await window.RequestUpdateAsync();
    }

    // ---------- быстрые переключатели ----------

    private void OnGameFilterChecked(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        var state = AppState.Instance;
        if (!state.IsGameFilterOn) state.GameFilter = GameFilterMode.All;
    }

    private void OnGameFilterUnchecked(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        var state = AppState.Instance;
        if (state.IsGameFilterOn) state.GameFilter = GameFilterMode.Disabled;
    }

    private void OnAutoStartChecked(object sender, RoutedEventArgs e) => SaveAutoStart(true);

    private void OnAutoStartUnchecked(object sender, RoutedEventArgs e) => SaveAutoStart(false);

    private void SaveAutoStart(bool on)
    {
        if (_syncing) return;
        if (AppSettings.Current.AutoStartBypass == on) return;

        AppSettings.Current.AutoStartBypass = on;
        AppSettings.Save();
    }
}

/// <summary>BypassState → состояние силового диска.</summary>
public sealed class BypassStateToDialStateConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is BypassState state
            ? state switch
            {
                BypassState.Running => DialState.Running,
                BypassState.Starting or BypassState.Stopping => DialState.Arming,
                BypassState.Failed => DialState.Fault,
                _ => DialState.Stopped,
            }
            : DialState.Stopped;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Binding.DoNothing;
}
