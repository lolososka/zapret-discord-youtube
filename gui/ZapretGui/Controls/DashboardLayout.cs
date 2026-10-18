using System.Windows;
using System.Windows.Controls;

namespace ZapretGui.Controls;

/// <summary>The same responsive layout is used by the production page and visual checks.</summary>
internal static class DashboardLayout
{
    public static bool Apply(FrameworkElement view, double width, double height, bool wasNarrow)
    {
        if (width < 1) return wasNarrow;
        var narrow = width < (wasNarrow ? 780 : 740) || height < 620;
        var grid = (Grid)view.FindName("BodyGrid");
        var aside = (Grid)view.FindName("Aside");
        var scroll = (ScrollViewer)view.FindName("AsideScroll");
        var column = (ColumnDefinition)view.FindName("AsideColumn");
        var gap = (ColumnDefinition)view.FindName("GapColumn");
        var well = (Border)view.FindName("PowerWell");
        if (narrow)
        {
            if (scroll.Content is not null) scroll.Content = null;
            scroll.Visibility = Visibility.Collapsed;
            aside.MinHeight = 0; aside.Margin = new Thickness(0,20,0,0);
            Grid.SetRow(aside,1); Grid.SetColumn(aside,0); Grid.SetColumnSpan(aside,3);
            if (!grid.Children.Contains(aside)) grid.Children.Add(aside);
            gap.Width = new GridLength(0); column.MinWidth = 0; column.MaxWidth = 0; column.Width = new GridLength(0);
        }
        else
        {
            if (grid.Children.Contains(aside)) grid.Children.Remove(aside);
            aside.Margin = default; Grid.SetRow(aside,0); Grid.SetColumn(aside,0); Grid.SetColumnSpan(aside,1);
            if (!ReferenceEquals(scroll.Content,aside)) scroll.Content = aside;
            scroll.Visibility = Visibility.Visible;
            column.MaxWidth = 320; column.MinWidth = 258; column.Width = new GridLength(.34,GridUnitType.Star);
            gap.Width = new GridLength(28);
            aside.MinHeight = Math.Max(0,Math.Floor(height)-1);
        }
        var boundHeight = Math.Max(0,Math.Floor(height)-1);
        grid.MinHeight = narrow ? 0 : boundHeight;
        well.Height = narrow ? double.NaN : Math.Max(580,boundHeight);
        scroll.MaxHeight = narrow ? double.PositiveInfinity : boundHeight;
        return narrow;
    }
}
