using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZapretGui.Core;

internal static class BrandIconFactory
{
    public static BitmapSource Create(Color accent)
    {
        var plate = new SolidColorBrush(accent); plate.Freeze();
        var glyph = new SolidColorBrush(Color.FromRgb(11,13,18)); glyph.Freeze();
        var z = Geometry.Parse("M20.736,19.008 L43.52,19.008 L29.248,38.272 L43.52,38.272 L43.52,44.992 L20.736,44.992 L35.008,25.728 L20.736,25.728 Z"); z.Freeze();
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRoundedRectangle(plate,null,new Rect(0,0,64,64),13.44,13.44);
            dc.DrawGeometry(glyph,null,z);
        }
        var image = new RenderTargetBitmap(64,64,96,96,PixelFormats.Pbgra32);
        image.Render(drawing); image.Freeze();
        return image;
    }
}
