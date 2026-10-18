namespace ZapretGui.Core;

internal readonly record struct PopupBounds(double Left,double Top,double Width,double Height);
internal static class PopupPlacement
{
    // Physical pixels throughout; supports monitors left/above the primary and side taskbars.
    public static PopupBounds Calculate(PopupBounds workArea,double anchorX,double anchorY,double width,double height,double gap=12)
    {
        if(!double.IsFinite(width)||!double.IsFinite(height)||width<=0||height<=0||workArea.Width<=0||workArea.Height<=0)
            throw new ArgumentOutOfRangeException(nameof(width));
        var left=Math.Clamp(anchorX-width+24,workArea.Left+gap,Math.Max(workArea.Left+gap,workArea.Left+workArea.Width-width-gap));
        var top=Math.Clamp(anchorY-height-gap,workArea.Top+gap,Math.Max(workArea.Top+gap,workArea.Top+workArea.Height-height-gap));
        return new(left,top,width,height);
    }
}
