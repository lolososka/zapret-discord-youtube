using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using ZapretGui.Controls;
using ZapretGui.Core;
using ZapretGui.Views;

namespace ZapretGui.Preview;

// Render-time checks use the real modal component with inert injected preparation.
// They never create files, launch a helper, or initialize production singletons.
internal static class GuiVisualChecks
{
    public static async Task RunSwitchChecksAsync(Window owner, Action<Window, string> capture)
    {
        static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        var style = (Style)owner.FindResource("ToggleSwitchStyle");
        var toggle = new ToggleButton { Style = style, IsChecked = true };
        System.Windows.Automation.AutomationProperties.SetName(toggle, "Проверять обновления");
        var other = new ToggleButton { Style = style, IsChecked = false };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(22) };
        row.Children.Add(toggle); row.Children.Add(other);
        var combo = new ComboBox { Style = (Style)owner.FindResource("ModernComboBoxStyle"), Width = 180,
            ItemsSource = new[] { "Quad9", "Cloudflare" }, SelectedIndex = 0 };
        row.Children.Add(combo);
        var test = new Window { Width = 320, Height = 115, Left = -14000, Top = -14000,
            ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
            Background = (System.Windows.Media.Brush)owner.FindResource("BrushSurfaceRaised"), Content = row, Owner = owner };
        object Part(string name) => toggle.Template.FindName(name, toggle);
        System.Windows.Media.TranslateTransform Shift() => (System.Windows.Media.TranslateTransform)Part("SwitchShift");
        bool HasClocks() => Shift().HasAnimatedProperties || ((FrameworkElement)Part("SwitchTrackOn")).HasAnimatedProperties || ((FrameworkElement)Part("SwitchThumbOn")).HasAnimatedProperties;
        var savedMotion = Fx.ReducedMotion;
        var savedAccent = ZapretGui.Themes.AccentManager.CurrentName;
        try
        {
            Fx.ReducedMotion = false;
            test.Show();
            await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Check(Shift().X == 20 && !HasClocks(), "Initially checked switches must render on without an entrance throw.");
            Check(toggle.ActualWidth == 48 && toggle.ActualHeight == 32, "Switch input target is too small.");
            combo.ApplyTemplate();
            var comboHost = (ToggleButton)combo.Template.FindName("ToggleHost", combo);
            Check(Math.Abs(comboHost.ActualWidth - combo.ActualWidth) < 1 && comboHost.ActualWidth >= 160,
                "The combo field collapsed to its chevron instead of filling the input.");
            Check(combo.Template.FindName("ComboFocusRing", combo) is Border && combo.SelectionBoxItem?.ToString() == "Quad9",
                "The combo field lost its selected value or keyboard-focus indicator.");
            combo.IsDropDownOpen = true;
            await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Check(((Popup)combo.Template.FindName("PART_Popup", combo)).IsOpen, "The restyled drop-down cannot open.");
            combo.SelectedIndex = 1; combo.IsDropDownOpen = false;
            Check(combo.SelectedItem?.ToString() == "Cloudflare", "Drop-down selection stopped working.");
            var peer = new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(toggle);
            var provider = (System.Windows.Automation.Provider.IToggleProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)!;
            Check(peer.GetName() == "Проверять обновления" && provider.ToggleState == System.Windows.Automation.ToggleState.On, "The native accessible name or toggle pattern is missing.");
            int changes = 0;
            toggle.Checked += (_, e) => { Check(!e.Handled, "Switch motion swallowed the Checked event."); changes++; };
            toggle.Unchecked += (_, e) => { Check(!e.Handled, "Switch motion swallowed the Unchecked event."); changes++; };
            provider.Toggle();
            await Task.Delay(45);
            Check(Shift().X > 0 && Shift().X < 20, "Switch thumb does not interpolate during a throw.");
            toggle.IsChecked = true; await Task.Delay(30); toggle.IsChecked = false;
            await Task.Delay(360);
            Check(Shift().X == 0 && !HasClocks() && changes == 3, "Rapid reversals left a wrong state, stacked clock, or duplicate toggle event.");

            var model = new SwitchBindingProbe();
            toggle.SetBinding(ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding(nameof(SwitchBindingProbe.Enabled)) { Source = model, Mode = System.Windows.Data.BindingMode.TwoWay });
            provider.Toggle();
            Check(model.Enabled, "A real Toggle pattern must still write a two-way binding.");
            toggle.IsChecked = false;
            Fx.ReducedMotion = true;
            Check(Shift().X == 0 && !HasClocks(), "Reduced motion failed to settle an in-flight switch.");
            model.Enabled = true;
            Check(Shift().X == 20 && !HasClocks(), "Reduced-motion model changes must render the true state instantly.");
            toggle.ClearValue(ToggleButton.IsCheckedProperty);
            toggle.IsChecked = false; Fx.ReducedMotion = false;
            toggle.IsChecked = true; await Task.Delay(25);
            toggle.IsEnabled = false;
            Check(Shift().X == 20 && !HasClocks(), "Disabling a control must stop its clocks without losing state.");
            bool disabledBlocked = false;
            try { provider.Toggle(); } catch (System.Windows.Automation.ElementNotEnabledException) { disabledBlocked = true; }
            Check(disabledBlocked && toggle.IsChecked == true, "A disabled switch remained operable.");
            toggle.IsEnabled = true;
            toggle.IsChecked = false; await Task.Delay(25); toggle.Visibility = Visibility.Collapsed;
            Check(Shift().X == 0 && !HasClocks(), "Hidden switches retained their motion.");
            toggle.Visibility = Visibility.Visible;
            toggle.IsChecked = true; await Task.Delay(25);
            var oldShift = Shift(); row.Children.Remove(toggle);
            await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Check(!oldShift.HasAnimatedProperties, "Unloaded switch retains animation clocks.");
            row.Children.Insert(0, toggle);
            await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Check(Shift().X == 20 && !HasClocks(), "Reloaded switches replayed their initial animation or lost state.");
            var oldTemplate = toggle.Template;
            toggle.Template = null;
            await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            toggle.Template = oldTemplate;
            await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Check(Shift().X == 20 && !HasClocks(), "A replaced template retained stale animation parts.");
            Fx.ReducedMotion = true; other.IsChecked = false;
            row.Children.Remove(combo);
            capture(test, "C:/Temp/zapret-switches-1.20.png");
            foreach (var preset in ZapretGui.Themes.AccentManager.Presets)
            {
                ZapretGui.MainWindow.ApplyAccent(preset.Name);
                Check(owner.FindResource("BrushAccentGradient") is System.Windows.Media.SolidColorBrush && owner.FindResource("BrushNavIndicator") is System.Windows.Media.SolidColorBrush,
                    "A preset restored gradient fills.");
            }
            ZapretGui.MainWindow.ApplyAccent("Black");
            var white = ((System.Windows.Media.SolidColorBrush)owner.FindResource("BrushAccentMid")).Color;
            Check(white.R == white.G && white.G == white.B && white.R >= 235,
                "Black mode must use a white graph, dial and active text.");
            Check(ZapretGui.Themes.AccentManager.CurrentName == "Black", "The black preset did not resolve.");
        }
        finally { test.Close(); Fx.ReducedMotion = savedMotion; ZapretGui.Themes.AccentManager.Apply(savedAccent); }
    }

    private sealed class SwitchBindingProbe : System.ComponentModel.INotifyPropertyChanged
    {
        private bool _enabled;
        public bool Enabled { get => _enabled; set { _enabled = value; PropertyChanged?.Invoke(this, new(nameof(Enabled))); } }
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    }

    public static async Task RunBackdropChecksAsync(CursorRevealSurface surface)
    {
        static int InkPixels(FrameworkElement element)
        {
            var width = Math.Max(1, (int)element.ActualWidth); var height = Math.Max(1, (int)element.ActualHeight);
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(element);
            var pixels = new byte[width * height * 4]; bitmap.CopyPixels(pixels, width * 4, 0);
            int count = 0; for (int index = 3; index < pixels.Length; index += 4) if (pixels[index] > 0) count++;
            return count;
        }
        var point = new Point(surface.ActualWidth * .24, surface.ActualHeight * .40);
        surface.ClearPreviewTrail();
        if (surface.IsHitTestVisible || surface.Focusable || surface.IsAnimating || InkPixels(surface) != 0)
            throw new InvalidOperationException("Resting backdrop intercepts input, renders ink or retains a timer.");
        surface.RenderPreviewTrail([point]);
        if (InkPixels(surface) < 100) throw new InvalidOperationException("The soft mask does not reveal the artwork.");
        Fx.ReducedMotion = false;
        surface.RenderPreviewTrail([point], animate: true);
        if (!surface.IsAnimating) throw new InvalidOperationException("Test interaction did not start its clock.");
        Fx.ReducedMotion = true;
        if (surface.IsAnimating || surface.ActiveMarks != 0 || InkPixels(surface) != 0)
            throw new InvalidOperationException("Reduced motion did not clear the effect immediately.");
        surface.RenderPreviewTrail([point], animate: true);
        Fx.CursorBackgroundEnabled = false;
        if (surface.IsAnimating || surface.ActiveMarks != 0) throw new InvalidOperationException("Disabling the backdrop retained its clock.");
        Fx.CursorBackgroundEnabled = true;
        surface.RenderPreviewTrail([point], animate: true);
        surface.Visibility = Visibility.Collapsed;
        await surface.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        if (surface.IsAnimating || surface.ActiveMarks != 0) throw new InvalidOperationException("Hidden backdrop retained interaction state.");
        surface.Visibility = Visibility.Visible;
        await surface.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        if (surface.Parent is Panel owner)
        {
            var index = owner.Children.IndexOf(surface);
            surface.RenderPreviewTrail([point], animate: true);
            owner.Children.Remove(surface);
            await surface.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            if (surface.IsAnimating || surface.ActiveMarks != 0) throw new InvalidOperationException("Unloaded backdrop retained its clock.");
            owner.Children.Insert(index, surface);
            await surface.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    public static async Task RunUpdateDialogChecksAsync(Window owner, Action<Window, string> capture)
    {
        static void Click(UpdateDialogWindow dialog) =>
            ((Button)dialog.FindName("UpdateButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        static UpdateDialogWindow Open(Window owner, Func<IProgress<double>, CancellationToken, Task<UpdatePreparation>> prepare,
            Action<UpdatePreparation>? discard = null)
        {
            var dialog = new UpdateDialogWindow("1.16.1", "1.18.0", prepare, discard)
            { Owner = owner, WindowStartupLocation = WindowStartupLocation.Manual, Left = -14000, Top = -14000 };
            dialog.Show();
            return dialog;
        }

        Fx.ReducedMotion = true;
        int starts = 0;
        var failed = Open(owner, (_, _) =>
        {
            starts++;
            return Task.FromResult(new UpdatePreparation(false, "Не удалось загрузить пакет. Повторите попытку."));
        });
        await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        if (starts != 0) throw new InvalidOperationException("Opening the production prompt started a download.");
        capture(failed, "C:/Temp/zapret-fluent-update-real.png");
        Click(failed);
        await UntilAsync(() => starts == 1 && ((Button)failed.FindName("UpdateButton")).IsEnabled);
        if (failed.UpdateAccepted) throw new InvalidOperationException("Failed download was accepted.");
        capture(failed, "C:/Temp/zapret-fluent-update-error.png");
        Click(failed);
        await UntilAsync(() => starts == 2 && ((Button)failed.FindName("UpdateButton")).IsEnabled);
        await failed.CancelAndCloseAsync();
        if (failed.IsVisible || failed.UpdateAccepted) throw new InvalidOperationException("Cancelling an idle prompt did not close it.");

        bool cancelled = false;
        var downloading = Open(owner, async (progress, token) =>
        {
            starts++;
            progress.Report(.42);
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { cancelled = true; throw; }
            return new UpdatePreparation(false, "Unreachable");
        });
        Click(downloading);
        await UntilAsync(() => starts == 3);
        await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        capture(downloading, "C:/Temp/zapret-fluent-update-progress.png");
        await downloading.CancelAndCloseAsync().WaitAsync(TimeSpan.FromSeconds(3));
        await downloading.PreparationSettled;
        if (!cancelled || downloading.UpdateAccepted || downloading.IsVisible)
            throw new InvalidOperationException("Production prompt failed to cancel its download.");

        var release = new ForkRelease("test", "1.18.0", "1.10.3", "https://example.invalid/", "test.zip",
            "https://example.invalid/test.zip", 1, new string('a', 64), "https://example.invalid/checksum");
        var prepared = new UpdatePreparation(true, "Verified test result", release,
            "C:/isolated-nonexistent/update-plan.json", new string('a', 64));
        int discarded = 0;
        Fx.ReducedMotion = false;
        var racing = Open(owner, (_, _) => Task.FromResult(prepared), _ => discarded++);
        Click(racing);
        await UntilAsync(() => racing.UpdateAccepted);
        // Cancel in the successful closing animation: a late Escape must still win.
        await racing.CancelAndCloseAsync();
        await UntilAsync(() => !racing.IsVisible);
        if (racing.UpdateAccepted || racing.PreparedUpdate is not null || discarded != 1)
            throw new InvalidOperationException("Cancel lost the successful closing-animation race.");

        Fx.ReducedMotion = true;
        var accepted = Open(owner, (_, _) => Task.FromResult(prepared));
        Click(accepted);
        await UntilAsync(() => !accepted.IsVisible);
        if (!accepted.UpdateAccepted || accepted.PreparedUpdate != prepared)
            throw new InvalidOperationException("Verified preparation did not reach the caller.");
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
}
