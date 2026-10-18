using System.Windows;
using System.Windows.Controls;

namespace ZapretGui.Controls;

/// <summary>One navigation tree for every placement; selection and keyboard focus stay intact.</summary>
internal static class ShellLayout
{
    public static void Apply(Window window, string? placement, string? variant = "List")
    {
        if (window.FindName("NavRail") is not Border rail ||
            window.FindName("RailLayout") is not Grid layout ||
            window.FindName("NavItems") is not StackPanel items ||
            window.FindName("NavScroll") is not ScrollViewer scroll) return;
        var top = placement == "Top";
        var right = placement == "Right";
        var compact = !top && variant == "Icons";
        DockPanel.SetDock(rail, top ? Dock.Top : right ? Dock.Right : Dock.Left);
        rail.Width = top ? double.NaN : compact ? 76 : window.ActualWidth is > 0 and < 1060 ? 172 : 196;
        rail.Height = top ? 68 : double.NaN;
        rail.BorderThickness = top ? new Thickness(0,0,0,1) : right ? new Thickness(1,0,0,0) : new Thickness(0,0,1,0);
        layout.RowDefinitions[0].Height = new GridLength(top ? 0 : 76);
        layout.RowDefinitions[1].Height = new GridLength(top ? 0 : 1);
        layout.RowDefinitions[2].Height = new GridLength(1, GridUnitType.Star);
        layout.RowDefinitions[3].Height = new GridLength(top ? 0 : 1);
        layout.RowDefinitions[4].Height = new GridLength(top ? 0 : 55);
        ((UIElement)window.FindName("NavBrand")).Visibility = top || compact ? Visibility.Collapsed : Visibility.Visible;
        ((UIElement)window.FindName("NavStatus")).Visibility = top || compact ? Visibility.Collapsed : Visibility.Visible;
        layout.RowDefinitions[0].Height = new GridLength(top ? 0 : compact ? 14 : 76);
        layout.RowDefinitions[4].Height = new GridLength(top || compact ? 0 : 55);
        items.Orientation = top ? Orientation.Horizontal : Orientation.Vertical;
        items.VerticalAlignment = top ? VerticalAlignment.Center : VerticalAlignment.Top;
        items.HorizontalAlignment = top ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        scroll.HorizontalScrollBarVisibility = top ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        scroll.VerticalScrollBarVisibility = top ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        foreach (RadioButton button in items.Children)
        {
            button.Margin = top ? new Thickness(2,0,2,0) : new Thickness(10,3,10,3);
            button.ToolTip = compact ? button.Content : null;
            System.Windows.Automation.AutomationProperties.SetName(button, button.Content?.ToString() ?? string.Empty);
            button.SetResourceReference(FrameworkElement.StyleProperty, top ? "TopNavItemStyle" : compact ? "IconNavItemStyle" : variant == "Line" ? "LineNavItemStyle" : "NavItemStyle");
        }
        if (window.FindName("ToastLayer") is FrameworkElement toasts)
            toasts.Margin = top ? new Thickness(0,112,0,0) : right ? new Thickness(0,44,rail.Width,0) : new Thickness(rail.Width,44,0,0);
    }
}
