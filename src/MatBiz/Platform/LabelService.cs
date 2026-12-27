using Avalonia.Threading;
using MatBiz.Contracts.Items;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;

namespace MatBiz.Platform;

/// <summary>An item and how many labels of it.</summary>
internal sealed record LabelOrder(ItemDto Item, int Count);

/// <summary>Labels of items on the printer of this computer that has them.</summary>
internal static class LabelService
{
    /// <summary>More of one item is a slip of the fingers.</summary>
    public const int Most = 500;

    public static IReadOnlyList<LabelFormat> Formats => LabelFormats.All;

    /// <summary>The label as a picture (PNG) in its own size.</summary>
    /// <exception cref="BusinessException">The code of the item has no bars, or none that fit.</exception>
    public static async Task<byte[]> RenderAsync(ItemDto item, LabelFormat format, int dpi = DocumentService.PrintDpi)
    {
        var content = LabelContent.Of(item);
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            using var picture = LabelView.Draw(content, format, dpi);
            using var stream = new MemoryStream();
            picture.Save(stream);
            return stream.ToArray();
        });
    }

    /// <summary>Prints the labels, those of one item together. All of them are drawn before the first one goes out: half a stack helps nobody.</summary>
    /// <exception cref="BusinessException">There is nothing to print, no printer is chosen, a label cannot be drawn, or the printer did not take the job.</exception>
    public static async Task PrintAsync(IReadOnlyList<LabelOrder> orders, LabelFormat format, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(orders);
        ArgumentNullException.ThrowIfNull(format);
        if (orders.Count == 0)
        {
            throw new BusinessException(T("Wähle zuerst einen Artikel.", "Choose an item first."));
        }

        if (orders.Any(order => order.Count is < 1 or > Most))
        {
            throw new BusinessException(F("Gib 1 bis {0} Etiketten an.", "Enter 1 to {0} labels.", Most), "count");
        }

        if (SettingsService.Get().Labels.Printer is not { Length: > 0 } printer)
        {
            throw new BusinessException(T("Wähle zuerst den Etikettendrucker.", "Choose the label printer first."), "printer");
        }

        var dpi = await Task.Run(() => Printing.DpiOf(printer), ct);
        var labels = new List<byte[]>();
        foreach (var order in orders)
        {
            try
            {
                var picture = await RenderAsync(order.Item, format, dpi);
                labels.AddRange(Enumerable.Repeat(picture, order.Count));
            }
            catch (BusinessException exception)
            {
                throw new BusinessException($"{order.Item.Name}: {exception.Message}");
            }
        }

        await PrintQueue.RunAsync(new PrintTask(T("Etiketten", "Labels"), null,
            token => Printing.PrintImagesAsync(T("Etiketten", "Labels"), labels, printer, new PaperSize(format.Width, format.Height), dpi, token)));
    }
}
