using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Wpf.Ui.Controls;
using ZapretGui.Controls;
using Button = Wpf.Ui.Controls.Button;

namespace ZapretGui.Preview;

public partial class PreviewWindow : FluentWindow
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch _uptime = new();
    private readonly CancellationTokenSource _lifetime = new();
    private bool _running, _connecting, _reduced, _ready;
    private ZapretGui.Views.UpdateDialogWindow? _dialog;
    private CancellationTokenSource? _download;
    private Task? _dialogTask;
    private System.Windows.Controls.Button? _previewUpdateButton;
    private string _currentPage = "panel";
    public Window? ActiveUpdatePreview => _dialog;

    public PreviewWindow()
    {
        InitializeComponent();
        _ready = true;
        _timer.Tick += (_, _) => OriginalDial.UptimeText = _uptime.Elapsed.ToString(@"mm\:ss");
        SelectPage("panel");
    }

    public void SelectPage(string page)
    {
        if (_dialog is not null) return;
        _currentPage = page;
        foreach (var item in new FrameworkElement[] { PanelPage, SpinnersPage, StrategiesPage, PrivacyPage, SettingsPage }) item.Visibility = Visibility.Collapsed;
        var target = page switch { "spinners" => (FrameworkElement)SpinnersPage, "strategies" => StrategiesPage,
            "privacy" => PrivacyPage, "settings" => SettingsPage, _ => PanelPage };
        target.Visibility = Visibility.Visible;
        PageTitle.Text = page switch { "spinners" => "Индикаторы", "strategies" => "Стратегии", "privacy" => "Приватность", "settings" => "Оформление", _ => "Панель" };
        PageSubtitle.Text = page switch { "spinners" => "SVG Spinners · нативная анимация", "strategies" => "Выбор профиля", "privacy" => "DNS · браузер · локальные данные", "settings" => "WPF UI · Fluent", _ => "Discord · YouTube · Telegram" };
        foreach (var nav in new[] { NavPanel, NavSpinners, NavStrategies, NavPrivacy, NavSettings })
        {
            var selected = (string)nav.Tag == page;
            nav.Background = new SolidColorBrush(selected ? Color.FromRgb(0x1B, 0x14, 0x2C) : Colors.Transparent);
            nav.Foreground = new SolidColorBrush(selected ? Color.FromRgb(0xDF, 0xD5, 0xFF) : Color.FromRgb(0x94, 0xA1, 0xB2));
        }
        if (!_reduced)
        {
            target.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { FillBehavior = FillBehavior.Stop });
            var move = new TranslateTransform();
            target.RenderTransform = move;
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(240))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        }
        else { target.BeginAnimation(OpacityProperty, null); target.Opacity = 1; target.RenderTransform = Transform.Identity; }
    }

    private void OnNavigate(object sender, RoutedEventArgs e) { if (sender is Button { Tag: string page }) SelectPage(page); }

    private async void OnPowerClick(object sender, EventArgs e)
    {
        if (_connecting) return;
        if (_running)
        {
            _running = false; _uptime.Reset(); _timer.Stop(); OriginalDial.UptimeText = "00:00";
            OriginalDial.State = DialState.Stopped; ProcessText.Text = "Остановлен"; ShowToast("Обход остановлен · образец");
            return;
        }
        _connecting = true; OriginalDial.State = DialState.Arming;
        ProcessText.Text = "Запускается…";
        try
        {
            await Task.Delay(1450, _lifetime.Token);
            _running = true; _uptime.Restart(); _timer.Start(); OriginalDial.State = DialState.Running;
            ProcessText.Text = "Запущен · образец";
            ShowToast("Обход включён · образец");
        }
        catch (OperationCanceledException) { }
        finally { _connecting = false; }
    }


    private void OnGraphSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Graph.Children.Clear();
        var width = Math.Max(1, e.NewSize.Width); var height = Math.Max(1, e.NewSize.Height);
        for (var index = 1; index < 3; index++) Graph.Children.Add(new Line { X2 = width, Y1 = height * index / 3, Y2 = height * index / 3, Stroke = new SolidColorBrush(Color.FromRgb(0x1A, 0x20, 0x2A)), StrokeThickness = 1 });
        var points = new PointCollection();
        for (var index = 0; index < 110; index++)
        {
            var spike = index is 12 or 35 or 75 or 95 ? .8 : .08 + .08 * Math.Abs(Math.Sin(index * 1.3));
            points.Add(new Point(index * width / 109, height * (1 - spike)));
        }
        Graph.Children.Add(new Polyline { Points = points, Stroke = new SolidColorBrush(Color.FromRgb(0x8B, 0x57, 0xFF)), StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round });
    }

    private void OnMotionToggle(object sender, RoutedEventArgs e) { if (_ready) SetMotionReduced(AnimationToggle.IsChecked != true); }
    private void OnReducedToggle(object sender, RoutedEventArgs e) { if (_ready) SetMotionReduced(ReducedToggle.IsChecked == true); }
    public void SetMotionReduced(bool reduced)
    {
        _reduced = reduced;
        Fx.ReducedMotion = reduced;
        foreach (var spinner in new[] { RingPreview, DotsPreview, PulsePreview }) spinner.ReduceMotion = reduced;
        if (ReducedToggle.IsChecked != reduced) ReducedToggle.IsChecked = reduced;
        if (AnimationToggle.IsChecked != !reduced) AnimationToggle.IsChecked = !reduced;
        foreach (var page in new FrameworkElement[] { PanelPage, SpinnersPage, StrategiesPage, PrivacyPage, SettingsPage })
        {
            page.BeginAnimation(OpacityProperty, null); page.Opacity = 1;
            if (reduced) page.RenderTransform = Transform.Identity;
        }
    }

    private async void OnUpdateClick(object sender, RoutedEventArgs e) => await ShowUpdatePreviewAsync();
    public async Task ShowUpdatePreviewAsync(bool captureOnly = false)
    {
        if (_dialog is not null) return;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = new ZapretGui.Views.UpdateDialogWindow("1.16.1", "1.18.0", async (progress, token) =>
        {
            _download = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, token);
            try
            {
                for (var value = 0; value <= 100; value += 2)
                {
                    progress.Report(value / 100d);
                    await Task.Delay(60, _download.Token);
                }
                return new ZapretGui.Core.UpdatePreparation(false, "Предпросмотр завершён. Файлы не скачивались, установка отключена.");
            }
            finally { _download?.Dispose(); _download = null; }
        }) { Owner = this };
        _dialog = dialog;
        DialogScrim.Visibility = Visibility.Visible;
        _dialogTask = closed.Task;
        _previewUpdateButton = (System.Windows.Controls.Button)dialog.FindName("UpdateButton");
        dialog.Closed += (_, _) =>
        {
            if (ReferenceEquals(_dialog, dialog)) _dialog = null;
            DialogScrim.Visibility = Visibility.Collapsed;
            closed.TrySetResult();
        };
        if (captureOnly)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
            dialog.Left = -14000; dialog.Top = -14000;
            dialog.Show();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            return;
        }
        dialog.ShowDialog();
    }

    public void CloseUpdatePreview()
    {
        if (_dialog is { } dialog) _ = dialog.CancelAndCloseAsync();
    }

    private void OnNotificationClick(object sender, RoutedEventArgs e) => ShowToast("Настройка сохранена · образец");
    private void OnStrategyClick(object sender, RoutedEventArgs e) => ShowToast("Стратегия выбрана · образец");
    private void OnPrivacyClick(object sender, RoutedEventArgs e) => ShowToast("Предпросмотр DNS · настройки не изменены");
    private void ShowToast(string message) => Notifications.Show(message);

    public void SetConnectedSample()
    {
        OriginalDial.State = DialState.Running;
        OriginalDial.UptimeText = "00:23";
        ProcessText.Text = "Запущен · образец";
    }

    public async Task RunToastChecksAsync()
    {
        for (var index = 0; index < 12; index++) Notifications.Show($"Образец уведомления {index}");
        if (Notifications.VisibleCount != 4) throw new InvalidOperationException("Notification stack exceeds four cards.");
        Root.Children.Remove(Notifications);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        if (Notifications.VisibleCount != 0) throw new InvalidOperationException("Unloaded notifications retained timers or cards.");
        Root.Children.Add(Notifications);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    public void RunIndicatorChecks()
    {
        foreach (var spinner in new[] { RingPreview, DotsPreview, PulsePreview })
        {
            spinner.ReduceMotion = true;
            if (spinner.IsAnimating) throw new InvalidOperationException("Reduced motion retained clocks.");
            spinner.ReduceMotion = false; spinner.IsActive = false;
            if (spinner.IsAnimating) throw new InvalidOperationException("Inactive spinner retained clocks.");
            spinner.IsActive = true; spinner.Visibility = Visibility.Collapsed;
            if (spinner.IsAnimating) throw new InvalidOperationException("Hidden spinner retained clocks.");
            spinner.Visibility = Visibility.Visible; spinner.ReduceMotion = true;
        }
    }

    public async Task RunDialogChecksAsync()
    {
        await ShowUpdatePreviewAsync(captureOnly: true);
        if (_download is not null) throw new InvalidOperationException("Opening the update dialog started work without consent.");
        var settled = _dialogTask!;
        _previewUpdateButton!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        using var consentTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (_download is null) await Task.Delay(10, consentTimeout.Token);
        if (_download is null) throw new InvalidOperationException("The update preview did not start after the explicit click.");
        var pending = _download;
        CloseUpdatePreview();
        if (!pending.IsCancellationRequested) throw new InvalidOperationException("Cancel did not stop the update simulation.");
        await settled.WaitAsync(TimeSpan.FromSeconds(3));
        await Task.Delay(150);
        if (_download is not null) throw new InvalidOperationException("Cancelled download simulation retained its lifetime.");
        if (Notifications.VisibleCount != 0) throw new InvalidOperationException("Cancellation produced a success notification.");
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _dialog is not null) { CloseUpdatePreview(); e.Handled = true; }
    }
    private void OnClosed(object? sender, EventArgs e) { _timer.Stop(); _download?.Cancel(); _lifetime.Cancel(); _lifetime.Dispose(); }
}
