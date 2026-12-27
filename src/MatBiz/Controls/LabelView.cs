using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Controls;

/// <summary>
/// The label of an item as it comes out of the printer. The preview, the printer and the tests get the same picture from the same lines here (<see cref="Draw"/>): what somebody sees is what sticks on
/// the goods. A bar is a whole number of dots wide, and the white room beside the bars is part of the picture.
/// </summary>
internal sealed class LabelView : Control
{
    /// <summary>No bar is finer (millimetres): a usual scanner reads that still.</summary>
    internal const double FinestBar = 0.165;

    /// <summary>And none is wider than it needs to be: a short code need not fill a big label.</summary>
    private const double WidestBar = 0.42;

    private RenderTargetBitmap? _picture;

    /// <summary>What it shows; null: nothing.</summary>
    public Bitmap? Picture => _picture;

    public void Show(LabelContent? content, LabelFormat format)
    {
        _picture?.Dispose();
        _picture = content is null ? null : Draw(content, format, DocumentService.PrintDpi);
        InvalidateMeasure();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_picture is { } picture)
        {
            context.DrawImage(picture, new Rect(Bounds.Size));
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_picture is not { } picture)
        {
            return default;
        }

        var (width, height) = (picture.PixelSize.Width / (double)DocumentService.PrintDpi * 96, picture.PixelSize.Height / (double)DocumentService.PrintDpi * 96);
        var scale = Math.Min(1.25, Math.Min(double.IsInfinity(availableSize.Width) ? 1.25 : availableSize.Width / width, double.IsInfinity(availableSize.Height) ? 1.25 : availableSize.Height / height));
        return new Size(width * scale, height * scale);
    }

    /// <summary>Draws a label in its own size.</summary>
    /// <exception cref="BusinessException">Its code has no bars, or none that fit onto this format.</exception>
    public static RenderTargetBitmap Draw(LabelContent content, LabelFormat format, int dpi)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(format);
        if (content.Code is not { } code)
        {
            throw new BusinessException(content.Problem ?? T("Dieser Artikel hat keinen Code.", "This item has no code."));
        }

        double Dots(double millimetres) => millimetres / 25.4 * dpi;
        var size = new PixelSize((int)Math.Round(Dots(format.Width)), (int)Math.Round(Dots(format.Height)));
        var bar = Math.Min(size.Width / (code.Modules + (2 * Barcode.QuietZone)), Math.Max(1, (int)Math.Floor(Dots(WidestBar))));
        if (bar < Dots(FinestBar))
        {
            throw new BusinessException(F("Der Code {0} ist zu lang für dieses Etikett.", "The code {0} is too long for this label.", code.Text));
        }

        var picture = new RenderTargetBitmap(size);
        using var context = picture.CreateDrawingContext();
        using var options = context.PushRenderOptions(new RenderOptions { EdgeMode = EdgeMode.Aliased, TextRenderingMode = TextRenderingMode.Antialias });
        context.FillRectangle(Brushes.White, new Rect(0, 0, size.Width, size.Height));
        var (left, top) = (Dots(LabelFormat.Margin), Dots(LabelFormat.Margin));
        var room = size.Width - (2 * left);

        var name = Words(content.Name, Dots(format.Name), isStrong: true);
        (name.MaxTextWidth, name.MaxLineCount, name.Trimming) = (room, format.NameLines, TextTrimming.CharacterEllipsis);
        context.DrawText(name, new Point(left, top));

        // from the foot upwards: the code in digits, the bars, and above them the number and the price
        var digits = Words(code.Text, Dots(format.Small));
        var digitsTop = size.Height - Dots(LabelFormat.Margin) - digits.Height;
        context.DrawText(digits, new Point((size.Width - digits.Width) / 2, digitsTop));
        var height = (int)Math.Round(Dots(format.Bars));
        var barsTop = (int)Math.Floor(digitsTop) - height;
        var at = (size.Width - (code.Modules * bar)) / 2;
        for (var part = 0; part < code.Widths.Count; part++)
        {
            var width = code.Widths[part] * bar;
            if (part % 2 == 0)
            {
                context.FillRectangle(Brushes.Black, new Rect(at, barsTop, width, height));
            }

            at += width;
        }

        var foot = barsTop - Dots(0.8);
        var price = Words(content.Price is { } amount ? Formats.Money(amount, Session.Company?.Currency) : "", Dots(format.Price), isStrong: true);
        context.DrawText(price, new Point(size.Width - left - price.Width, foot - price.Height));
        var number = Words(content.Number, Dots(format.Small));
        (number.MaxTextWidth, number.MaxLineCount, number.Trimming) = (Math.Max(1, room - price.Width - Dots(2)), 1, TextTrimming.CharacterEllipsis);
        context.DrawText(number, new Point(left, foot - price.Height + price.Baseline - number.Baseline));
        return picture;
    }

    private static FormattedText Words(string text, double size, bool isStrong = false) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, isStrong ? FontWeight.SemiBold : FontWeight.Normal), size, Brushes.Black);
}
