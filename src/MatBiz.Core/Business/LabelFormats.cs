using MatBiz.Contracts.Items;
using MatBiz.Domain;
using MatBiz.Domain.Items;
using MatBiz.Domain.Tax;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Core.Business;

/// <summary>A label as data: its size and where its words and bars stand, all in millimetres. Another format is another line in <see cref="LabelFormats"/>.</summary>
/// <param name="Key">What the settings remember.</param>
/// <param name="Width">Its width.</param>
/// <param name="Height">Its height.</param>
/// <param name="Name">How high the letters of the name are.</param>
/// <param name="NameLines">So many lines the name may take.</param>
/// <param name="Price">How high the letters of the price are.</param>
/// <param name="Small">How high those of the item number and below the bars are.</param>
/// <param name="Bars">How high the bars are.</param>
public sealed record LabelFormat(string Key, double Width, double Height, double Name, int NameLines, double Price, double Small, double Bars)
{
    /// <summary>The white edge: a printer of labels never draws up to the cut.</summary>
    public const double Margin = 2;

    /// <summary>"57 × 32 mm".</summary>
    public string Title => F("{0:0.#} × {1:0.#} mm", "{0:0.#} × {1:0.#} mm", Width, Height);
}

/// <summary>The formats that come with MatBiz.</summary>
public static class LabelFormats
{
    public static IReadOnlyList<LabelFormat> All { get; } =
    [
        new("57x32", 57, 32, Name: 3.4, NameLines: 2, Price: 4.6, Small: 2.5, Bars: 9),
        new("62x29", 62, 29, Name: 3.4, NameLines: 1, Price: 4.6, Small: 2.5, Bars: 9.5),
        new("100x50", 100, 50, Name: 5, NameLines: 2, Price: 8, Small: 3.4, Bars: 16),
    ];

    /// <summary>The format of a key; the first one for a key nobody knows any more.</summary>
    public static LabelFormat Of(string? key) => All.FirstOrDefault(format => format.Key == key) ?? All[0];
}

/// <summary>What stands on the label of an item.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Number">Its number.</param>
/// <param name="Price">What it costs with the tax; null: it has no price, and none is written.</param>
/// <param name="Code">Its bars; null: none can be made, <paramref name="Problem"/> says why.</param>
/// <param name="Problem">Why it cannot be printed.</param>
public sealed record LabelContent(string Name, string Number, decimal? Price, Barcode? Code, string? Problem)
{
    /// <summary>The label of an item: its EAN, else its other GTIN or its number in Code 128.</summary>
    public static LabelContent Of(ItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var (code, problem) = CodeOf(item);
        return new LabelContent(item.Name, item.Number, GrossPriceOf(item), code, problem);
    }

    /// <summary>What an item costs with the tax of today; null: it has no price, or nobody knows its rate.</summary>
    public static decimal? GrossPriceOf(ItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.SalesPrice is not { } price ? null : item.PriceMode == PriceMode.Gross ? price
            : TaxProfiles.Find(Session.Company?.Country) is { } profile ? ItemService.RatesOf(profile, AppClock.Today).Convert(price, item.PriceMode, PriceMode.Gross, item.RateClass) : null;
    }

    private static (Barcode? Code, string? Problem) CodeOf(ItemDto item)
    {
        var gtin = Gtin.Clean(item.Gtin);
        try
        {
            return (gtin.Length is 12 or 13 && Gtin.IsValid(gtin) ? Barcodes.Ean13(gtin.PadLeft(13, '0')) : Barcodes.Code128(gtin.Length > 0 ? gtin : item.Number), null);
        }
        catch (BusinessException exception)
        {
            return (null, exception.Message);
        }
    }
}
