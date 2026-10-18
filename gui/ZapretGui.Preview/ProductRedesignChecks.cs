using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ZapretGui.Controls;

namespace ZapretGui.Preview;

internal static class ProductRedesignChecks
{
    public static async Task RunAsync(Window window, FrameworkElement dashboard, Action<Window,string> capture)
    {
        static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        var rail = (Border)window.FindName("NavRail");
        var nav = (StackPanel)window.FindName("NavItems");
        var host = (ContentControl)window.FindName("PageHost");
        var selected = nav.Children.OfType<RadioButton>().Single(button => button.IsChecked == true);
        foreach (var size in new[] { (880d,600d), (1040d,740d), (1240d,850d), (1600d,960d) })
        {
            window.Width = size.Item1; window.Height = size.Item2;
            foreach (var placement in new[] { "Left","Top","Right" })
            {
                ShellLayout.Apply(window,placement);
                await window.Dispatcher.InvokeAsync(() => { },DispatcherPriority.ApplicationIdle);
                Check(selected.IsChecked == true && ReferenceEquals(host.Content,dashboard), "Changing navigation replaced a page or selection.");
                var bounds = host.TransformToAncestor(window).TransformBounds(new Rect(host.RenderSize));
                Check(bounds.Width >= 650 && bounds.Right <= window.ActualWidth + 1 && bounds.Bottom <= window.ActualHeight + 1, "Page host escaped the resized shell.");
                Check(DockPanel.GetDock(rail) == (placement == "Top" ? Dock.Top : placement == "Right" ? Dock.Right : Dock.Left), "Navigation dock mismatch.");
                var well = (Border)dashboard.FindName("PowerWell");
                var aside = (Grid)dashboard.FindName("Aside");
                if (placement != "Top" && size.Item1 == 880) Check(Grid.GetRow(aside) == 1, "Small windows must stack the secondary panel.");
                Check(well.ActualWidth > 280, "The connection control collapsed.");
                if (size.Item1 == 1240 || size.Item1 == 880) capture(window,$"C:/Temp/zapret-layout-{placement.ToLowerInvariant()}-{(int)size.Item1}.png");
            }
        }
        window.Width = 1240; window.Height = 850; ShellLayout.Apply(window,"Left");
        await window.Dispatcher.InvokeAsync(() => { },DispatcherPriority.ApplicationIdle);
        var oldBackdrop = (CursorRevealSurface)dashboard.FindName("CursorBackground");
        Check(oldBackdrop.Visibility == Visibility.Collapsed && !oldBackdrop.IsAnimating,"The old hover spotlight is still active.");
        var field = (PacketField)((AmbientBackground)window.FindName("AmbientLayer")).Content;
        Check(!field.IsHitTestVisible && !field.Focusable && field.ParticleCount is > 0 and <= 180,"Particle background intercepts input or exceeds the bounded budget.");
        Fx.ReducedMotion = false;
        field.SetPreviewPointer(new Point(field.ActualWidth * .4, field.ActualHeight * .4));
        var clock = Stopwatch.StartNew();
        for (int frame = 0; frame < 10000; frame++) field.Step(1d/60);
        clock.Stop();
        var stepMs = clock.Elapsed.TotalMilliseconds / 10000;
        Check(stepMs < 2,"The particle simulation exceeds its per-frame budget.");
        Fx.ReducedMotion = true;
        Check(!field.IsRendering,"Reduced motion retained the background rendering subscription.");
        field.Visibility = Visibility.Collapsed;
        await window.Dispatcher.InvokeAsync(() => { },DispatcherPriority.ApplicationIdle);
        Check(!field.IsRendering,"Hidden background retained its rendering subscription.");
        field.Visibility = Visibility.Visible;

        var line = new LoadingLine { Width = 920, Height = 2 };
        line.Measure(new Size(920,2)); line.Arrange(new Rect(0,0,920,2));
        Fx.ReducedMotion = false;
        var phase = (DependencyProperty)typeof(LoadingLine).GetField("PhaseProperty",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
        line.SetValue(phase,.94);
        var image = new RenderTargetBitmap(920,2,96,96,PixelFormats.Pbgra32); image.Render(line);
        var pixels = new byte[920*2*4]; image.CopyPixels(pixels,920*4,0);
        Check(pixels[880*4] > 150,"The loading sweep cannot reach the right side of a wide window.");
        Fx.ReducedMotion = true;
        File.WriteAllText("C:/Temp/zapret-redesign-checks.txt",$"PASS: 12 shell layouts at 880/1040/1240/1600 DIP; same selected navigation/page; real responsive dashboard; removed spotlight; bounded {field.ParticleCount} native particles; simulation {stepMs:F4} ms/frame (CPU step only, not an end-to-end FPS claim); lifecycle/reduced motion; full-width activity sweep at 920 DIP. Version unchanged.");
    }
}
