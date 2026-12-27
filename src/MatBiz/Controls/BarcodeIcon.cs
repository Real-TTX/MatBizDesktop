using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>Bars between two edges: the sign of the scanner. The icons of MatDesktop have none for it.</summary>
internal sealed class BarcodeIcon : Avalonia.Controls.Shapes.Path
{
    public BarcodeIcon(double size = 16)
    {
        (Width, Height, Stretch, StrokeThickness, StrokeLineCap, VerticalAlignment) = (size, size, Stretch.None, 1.4, PenLineCap.Round, VerticalAlignment.Center);
        Data = Geometry.Parse("M1.5,4.5 V2.5 H3.5 M12.5,2.5 H14.5 V4.5 M14.5,11.5 V13.5 H12.5 M3.5,13.5 H1.5 V11.5 M4.5,5.5 V10.5 M7,5.5 V10.5 M9,5.5 V10.5 M11.5,5.5 V10.5");
        this.Use(StrokeProperty, "Mat.TextMuted");
    }

    protected override System.Type StyleKeyOverride => typeof(Avalonia.Controls.Shapes.Path);
}
