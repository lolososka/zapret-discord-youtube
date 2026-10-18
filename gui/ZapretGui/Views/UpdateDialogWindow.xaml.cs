using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using ZapretGui.Controls;
using ZapretGui.Core;

namespace ZapretGui.Views;

public partial class UpdateDialogWindow : Window
{
    private readonly UpdatePromptSession _session;
    private Window? _observedOwner;
    private bool _closeRequested;
    private bool _allowClose;
    private bool _closed;
    private bool _closingAnimation;
    private readonly Action<UpdatePreparation>? _discardPrepared;

    public UpdateDialogWindow(
        string currentVersion,
        string offeredVersion,
        Func<IProgress<double>, CancellationToken, Task<UpdatePreparation>> prepare,
        Action<UpdatePreparation>? discardPrepared = null)
    {
        _session = new UpdatePromptSession(prepare, discardPrepared);
        _discardPrepared = discardPrepared;
        InitializeComponent();
        CurrentVersionText.Text = UpdatePromptSession.DisplayText(currentVersion, "—", 28);
        OfferedVersionText.Text = UpdatePromptSession.DisplayText(offeredVersion, "—", 28);
    }

    public UpdatePreparation? PreparedUpdate { get; private set; }
    public bool UpdateAccepted { get; private set; }
    public Task PreparationSettled => _session.Settled;
    public Task CancelAndCloseAsync() => RequestCancelAsync();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _observedOwner = Owner;
        if (_observedOwner is not null) _observedOwner.Closed += OnOwnerClosed;
        CancelButton.Focus();
        if (Fx.ReducedMotion) return;
        var duration = TimeSpan.FromMilliseconds(230);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        DialogSurface.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        SurfaceTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(10, 0, duration) { EasingFunction = ease });
    }

    private async void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_session.IsBusy || _closeRequested || _closed) return;
        UpdateButton.IsEnabled = false;
        UpdateButton.Content = "Загрузка…";
        FailurePanel.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        StageText.Text = "Подготовка…";
        ProgressText.Text = "0%";
        DownloadProgressBar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);
        DownloadProgressBar.Value = 0;
        DownloadProgressBar.IsIndeterminate = true;
        var progress = new Progress<double>(ReportProgress);
        try
        {
            var prepared = await _session.StartAsync(progress);
            if (_closed || _closeRequested || _session.CancellationRequested) return;
            DownloadProgressBar.IsIndeterminate = false;
            if (!UpdatePromptSession.IsValidatedPreparation(prepared))
            {
                ShowFailure(prepared.Message);
                return;
            }
            PreparedUpdate = prepared;
            UpdateAccepted = true;
            StageText.Text = "Пакет проверен";
            ProgressText.Text = "Готово";
            DownloadProgressBar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);
            DownloadProgressBar.Value = 1;
            await FinishCloseAsync(accepted: true);
        }
        catch
        {
            if (!_closed && !_closeRequested)
                ShowFailure("Не удалось подготовить обновление. Попробуйте ещё раз.");
        }
    }

    private void ReportProgress(double value)
    {
        if (_closed || _closeRequested || !_session.IsBusy) return;
        var download = UpdatePromptSession.DownloadProgress(value);
        // A complete transfer is not a verified package: there is deliberately no
        // 100% label until the preparer validates the archive and helper plan.
        if (download >= 1)
        {
            StageText.Text = "Проверка пакета…";
            ProgressText.Text = "SHA-256";
            DownloadProgressBar.IsIndeterminate = true;
            return;
        }
        StageText.Text = "Загрузка обновления…";
        ProgressText.Text = $"{Math.Floor(download * 100):0}%";
        DownloadProgressBar.IsIndeterminate = false;
        var target = download * 0.95;
        if (Fx.ReducedMotion)
        {
            DownloadProgressBar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, null);
            DownloadProgressBar.Value = target;
        }
        else
        {
            DownloadProgressBar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                new DoubleAnimation(target, TimeSpan.FromMilliseconds(160))
                { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    private void ShowFailure(string message)
    {
        ProgressPanel.Visibility = Visibility.Collapsed;
        FailureText.Text = UpdatePromptSession.DisplayText(message, "Обновление не применено.");
        FailurePanel.Visibility = Visibility.Visible;
        UpdateButton.Content = "Повторить";
        UpdateButton.IsEnabled = true;
        CancelButton.Focus();
    }

    private async void OnCancelClick(object sender, RoutedEventArgs e) => await RequestCancelAsync();

    private async Task RequestCancelAsync()
    {
        if (_closeRequested || _closed) return;
        _closeRequested = true;
        _session.Cancel();
        if (UpdateAccepted && PreparedUpdate is { } prepared)
        {
            UpdateAccepted = false; PreparedUpdate = null;
            try { _discardPrepared?.Invoke(prepared); } catch { }
        }
        UpdateButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        CloseButton.IsEnabled = false;
        if (_session.IsBusy)
        {
            StageText.Text = "Отмена загрузки…";
            ProgressText.Text = string.Empty;
            DownloadProgressBar.IsIndeterminate = true;
            // Network implementations must observe the token. A non-cooperative
            // injected factory cannot keep a cancelled modal window open forever;
            // its eventual result is still rejected and passed to the discard hook.
            await Task.WhenAny(_session.Settled, Task.Delay(TimeSpan.FromSeconds(6)));
        }
        if (!_closed) await FinishCloseAsync(accepted: false);
    }

    private async Task FinishCloseAsync(bool accepted)
    {
        if (_closed || _closingAnimation) return;
        _closingAnimation = true;
        UpdateButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        CloseButton.IsEnabled = false;
        if (!Fx.ReducedMotion)
        {
            var duration = TimeSpan.FromMilliseconds(130);
            DialogSurface.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, duration) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } });
            await Task.Delay(duration);
        }
        if (_closed) return;
        _allowClose = true;
        try { DialogResult = accepted && !_closeRequested && UpdateAccepted; }
        catch (InvalidOperationException) { Close(); } // Safe modeless previews.
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        _ = RequestCancelAsync();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _closed = true;
        _session.Dispose();
        if (_observedOwner is not null) _observedOwner.Closed -= OnOwnerClosed;
        _observedOwner = null;
    }

    private void OnOwnerClosed(object? sender, EventArgs e)
    {
        _closeRequested = true;
        _session.Cancel();
        UpdateAccepted = false;
        PreparedUpdate = null;
        _allowClose = true;
        if (!_closed) Close();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        _ = RequestCancelAsync();
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || e.OriginalSource is System.Windows.Controls.Button) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }
}
