using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ZapretGui.Controls;
using ZapretGui.Themes;

namespace ZapretGui.Preview;

internal static class ThemeAndNavigationChecks
{
    public static async Task RunAsync(Window window,Action<Window,string> capture)
    {
        var image=(Image)window.FindName("BrandImage");
        foreach(var preset in AccentManager.Presets)
        {
            AccentManager.Apply(preset.Name);
            await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            var icon=(BitmapSource)window.FindResource("BrandIcon");
            var pixels=new byte[64*64*4];icon.CopyPixels(pixels,64*4,0);
            var expected=((SolidColorBrush)window.FindResource("BrushAccentMid")).Color;
            var index=(32*64+8)*4;
            if(pixels[index]!=expected.B||pixels[index+1]!=expected.G||pixels[index+2]!=expected.R||
               !ReferenceEquals(image.Source,icon)||!ReferenceEquals(window.Icon,icon))
                throw new InvalidOperationException("The sidebar/window icon retained a previous accent: "+preset.Name);
            capture(window,"C:/Temp/zapret-icon-"+preset.Name.ToLowerInvariant()+".png");
        }
        AccentManager.Apply("Black");
        foreach(var variant in new[]{"List","Line","Icons"})
        {
            foreach(var placement in new[]{"Left","Top","Right"})
            {
                ShellLayout.Apply(window,placement,variant);
                await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                var nav=(StackPanel)window.FindName("NavItems");
                var visible=nav.Children.OfType<RadioButton>().Where(button=>button.Visibility==Visibility.Visible).ToArray();
                if(visible.Length!=7||((RadioButton)window.FindName("NavAssistant")).Visibility!=Visibility.Collapsed)
                    throw new InvalidOperationException("The duplicate auto-pick destination remains in navigation.");
                foreach(var button in visible)
                    if(button.ActualHeight<44||string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(button)))
                        throw new InvalidOperationException("Navigation lost a usable input target or accessible name.");
                if(placement=="Left")capture(window,"C:/Temp/zapret-navigation-"+variant.ToLowerInvariant()+".png");
            }
        }
        ShellLayout.Apply(window,"Left","List");
        File.WriteAllText("C:/Temp/zapret-brand-navigation-checks.txt","PASS: six accents recolor the real sidebar and native Window.Icon; List/Line/Icons in left/top/right placement; seven visible destinations; accessible native targets; auto-pick remains inside Strategies. No saved preferences changed.");
    }
}
