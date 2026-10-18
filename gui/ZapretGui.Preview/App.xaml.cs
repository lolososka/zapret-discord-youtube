using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Wpf.Ui.Appearance;

namespace ZapretGui.Preview;

public partial class PreviewApp : Application
{
    private async void OnStartup(object sender, StartupEventArgs e)
    {
        // This app never initializes AppState, TelegramProxy, drivers, DNS or update services.
        try
        {
            ApplicationAccentColorManager.Apply(Color.FromRgb(0xF2, 0xF2, 0xF2), ApplicationTheme.Dark);
            ZapretGui.Themes.AccentManager.Apply("Black");
            if (e.Args.Length == 0 || e.Args.Contains("--full-render") || e.Args.Contains("--full-ui"))
            {
                await FullUiReview.ShowAsync(e.Args.Contains("--full-render"), Capture);
                return;
            }
            var window = new PreviewWindow();
            MainWindow = window;
            var render = e.Args.Contains("--render");
            if (render) { window.Left = -15000; window.Top = -15000; window.ShowInTaskbar = false; window.WindowStartupLocation = WindowStartupLocation.Manual; }
            window.Show();
            if (!render) return;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(200);
            window.SetMotionReduced(true);
            Capture(window, "C:/Temp/zapret-fluent-panel.png");
            window.SetConnectedSample();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Capture(window, "C:/Temp/zapret-fluent-panel-active.png");
            await window.ShowUpdatePreviewAsync(captureOnly: true);
            Capture(window.ActiveUpdatePreview ?? window, "C:/Temp/zapret-fluent-update.png");
            window.CloseUpdatePreview();
            window.SelectPage("spinners");
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Capture(window, "C:/Temp/zapret-fluent-spinners.png");
            window.RunIndicatorChecks();
            window.SelectPage("panel");
            window.Width = 1040; window.Height = 740;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Capture(window, "C:/Temp/zapret-fluent-panel-small.png");
            await window.RunDialogChecksAsync();
            await GuiVisualChecks.RunUpdateDialogChecksAsync(window, Capture);
            await window.RunToastChecksAsync();
            File.WriteAllText("C:/Temp/zapret-fluent-preview-checks.txt", "PASS: WPF UI 4.3.0; original PowerDial; native SVG adaptations; motion lifecycle; production dialog consent/cancel/retry/closing race; toast cap/unload; no production singleton or network mutation.");
            window.Close();
        }
        catch (Exception exception)
        {
            File.WriteAllText("C:/Temp/zapret-fluent-preview-error.txt", exception.ToString());
            if (e.Args.Contains("--render") || e.Args.Contains("--full-render")) Shutdown(1);
            else MessageBox.Show(exception.Message, "Предпросмотр", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static void Capture(Window window, string path)
    {
        window.UpdateLayout();
        var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(path);
        encoder.Save(output);
    }
}
