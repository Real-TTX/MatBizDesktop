using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Contracts.Items;
using MatBiz.Pages;
using MatBiz.Platform;
using MatBiz.Tests;

namespace MatBiz.UiTests;

/// <summary>The labels, measured in the picture that goes to the printer.</summary>
public sealed class LabelTests : RecordWorld
{
    private static ItemDto Item => SampleCompany.Items().Single(item => item.Id == Turntable);

    [AvaloniaFact]
    public async Task A_label_renders_at_its_size_in_300_dpi_with_name_number_price_and_barcode()
    {
        Session.OpenSample();
        Assert.Equal(891.31m, LabelContent.Of(Item).Price); // with the tax, as it stands on the shelf
        foreach (var format in LabelFormats.All)
        {
            var dots = await DotsAsync(Item, format);
            Assert.Equal((int)Math.Round(format.Width / 25.4 * 300), dots.Width);
            Assert.Equal((int)Math.Round(format.Height / 25.4 * 300), dots.Height);

            // the bars, read back from one row of dots
            var bars = Barcodes.Ean13("4006381333931");
            var row = Enumerable.Range(0, dots.Height).First(y => ReadRow(dots, y).Count == bars.Widths.Count && ReadRow(dots, y).SequenceEqual(ReadRow(dots, y + 30))); // a row of the name is another one a moment lower
            var read = ReadRow(dots, row);
            var bar = read[0].Length;
            Assert.True(bar >= 0.165 / 25.4 * 300, $"{format.Key}: a bar is {bar} dots wide");
            Assert.Equal(bars.Widths, read.Select(run => run.Length / (double)bar).Select(width => width == Math.Truncate(width) ? (int)width : -1));
            Assert.True(read[0].Start >= 11 * bar && dots.Width - read[^1].Start - read[^1].Length >= 7 * bar, "The white room beside the bars is too small");

            // name, number, price and digits: each changes its own part of the label and nothing else
            foreach (var other in new[] { Item with { Name = "Ganz etwas anderes" }, Item with { Number = "B-77777" }, Item with { SalesPrice = 12 } })
            {
                var changed = await DotsAsync(other, format);
                Assert.True(Enumerable.Range(0, dots.Dark.Length).Count(dot => dots.Dark[dot] != changed.Dark[dot]) > 50, $"{format.Key}: the label does not show it");
                Assert.Equal(read, ReadRow(changed, row));
            }

            // nothing up to the cut
            var edge = (int)(1.5 / 25.4 * 300);
            Assert.DoesNotContain(Enumerable.Range(0, dots.Dark.Length), dot => dots.Dark[dot] && (dot % dots.Width < edge || dot % dots.Width >= dots.Width - edge || dot / dots.Width < edge || dot / dots.Width >= dots.Height - edge));
        }
    }

    [AvaloniaFact]
    public async Task A_label_that_cannot_be_read_is_not_printed()
    {
        Session.OpenSample();
        SettingsService.Update(settings => settings with { Labels = new LabelPrinting { Printer = Data.Printer.DefaultPrinter } });
        var endless = Item with { Gtin = null, Number = new string('A', 60) };
        var refused = await Assert.ThrowsAsync<BusinessException>(() => LabelService.PrintAsync([new LabelOrder(Item, 1), new LabelOrder(endless, 1)], LabelFormats.All[0]));
        Assert.Contains("ist zu lang für dieses Etikett", refused.Message, StringComparison.Ordinal);
        Assert.Empty(Data.Printer.Jobs); // also not the ones before it
        await Assert.ThrowsAsync<BusinessException>(() => LabelService.PrintAsync([new LabelOrder(Item, LabelService.Most + 1)], LabelFormats.All[0]));
        SettingsService.Update(settings => settings with { Labels = new LabelPrinting() });
        Assert.Contains("Etikettendrucker", (await Assert.ThrowsAsync<BusinessException>(() => LabelService.PrintAsync([new LabelOrder(Item, 1)], LabelFormats.All[0]))).Message, StringComparison.Ordinal);
        Assert.Empty(Data.Printer.Jobs);
    }

    [AvaloniaFact]
    public async Task The_page_prints_so_many_of_each_on_the_chosen_printer_and_format()
    {
        var printer = new MemoryPrinter("Büro") { Others = ["Zebra ZD421"], Dpi = 203 };
        Printing.UseForTests(printer);
        var window = await OpenAsync();
        var list = await ShowAsync<ItemsPage>(window, ItemPages.Key);
        list.List.Table.SelectedItem = ItemService.Find(Turntable);
        await SettledAsync(window);
        WindowTests.Click(list.LabelButton);
        await SettledAsync(window);
        var page = Assert.IsType<LabelPage>(window.CurrentPage);
        Assert.Equal(Turntable, Assert.Single(page.Orders).Item.Id);
        Assert.NotNull(page.Label.Picture);

        // no printer yet: the page says so at its field
        WindowTests.Click(page.PrintButton);
        await SettledAsync(window);
        Assert.Empty(printer.Jobs);
        await TestData.UntilAsync(() => page.PrinterChoice.ItemCount == 3);
        page.PrinterChoice.SelectedIndex = 2;
        page.FormatChoice.SelectedIndex = 2;
        page.CountBox.Text = "3";
        Scanner.Scan(window, "A-00301");
        Scanner.Scan(window, "A-00301");
        await SettledAsync(window);
        Assert.Equal([(Turntable, 3), (SampleStock.Belt, 2)], page.Orders.Select(order => (order.Item.Id, order.Count)));
        TestData.Keep(window, "labels");
        WindowTests.Click(page.PrintButton);
        await TestData.UntilAsync(() => printer.Jobs.Count == 1);
        await SettledAsync(window);
        var job = printer.Jobs[0];
        Assert.Equal(("Zebra ZD421", 5, 203, 100d, 50d), (job.Printer, job.Pages.Count, job.Dpi, job.Paper!.Width, job.Paper.Height));
        Assert.Equal("5 Etiketten gesendet.", page.Page.Message.Text);
        Assert.Equal(new LabelPrinting { Printer = "Zebra ZD421", Format = "100x50" }, SettingsService.Get().Labels);

        page.CountBox.Text = "viele";
        WindowTests.Click(page.PrintButton);
        await SettledAsync(window);
        Assert.Single(printer.Jobs);
        WindowTests.Close(window);
    }

    /// <summary>The label goes onto the goods: its price is the one of now, however long the page is open.</summary>
    [AvaloniaFact]
    public async Task The_labels_have_the_price_of_now_and_no_number_is_guessed()
    {
        SettingsService.Update(settings => settings with { Labels = new LabelPrinting { Printer = Data.Printer.DefaultPrinter } });
        var window = await OpenAsync();
        var page = new LabelPage(ItemService.Find(Turntable));
        window.Show(ItemPages.Key, page);
        await SettledAsync(window);
        await TestData.UntilAsync(() => page.PrinterChoice.ItemCount == 2);

        // a scan in the field of the number, or too many digits: nothing falls over, and the page goes on
        foreach (var wrong in new[] { "4006381333931", "99999999999999999999", "", "0", "2,5", "501" })
        {
            page.CountBox.Text = wrong;
            await TestData.SettleAsync(2);
            WindowTests.Click(page.PrintButton);
            await SettledAsync(window);
            Assert.Empty(Data.Printer.Jobs);
            Assert.Equal(wrong, page.CountBox.Text);
            page.FormatChoice.SelectedIndex = page.FormatChoice.SelectedIndex == 0 ? 1 : 0; // shows the label anew
            page.CountBox.Text = "3";
            await TestData.SettleAsync(2);
            Assert.Equal(3, page.Orders[0].Count);
        }

        // another price while it is open, and while another page is
        Biz.Records().Store(Biz.Records().Items.Single(item => item.Id == Turntable) with { SalesPrice = 500, Name = "Plattenspieler, neu" });
        Assert.True(await SyncService.SyncNowAsync());
        await TestData.UntilAsync(() => page.Orders[0].Item.SalesPrice == 500);
        Assert.Equal("Plattenspieler, neu", page.Orders[0].Item.Name);
        page.CountBox.Text = "2";
        window.ShowToday();
        await SettledAsync(window);
        Biz.Records().Store(Biz.Records().Items.Single(item => item.Id == Turntable) with { SalesPrice = 400 });
        Assert.True(await SyncService.SyncNowAsync());
        window.GoBack();
        await SettledAsync(window);
        Assert.Same(page, window.CurrentPage);
        Assert.Equal((400m, 2), (page.Orders[0].Item.SalesPrice!.Value, page.Orders[0].Count));
        WindowTests.Click(page.PrintButton);
        await TestData.UntilAsync(() => Data.Printer.Jobs.Count == 1);
        await SettledAsync(window);
        Assert.Equal(await LabelService.RenderAsync(ItemService.Find(Turntable)!, LabelFormats.Of(SettingsService.Get().Labels.Format)), Data.Printer.Jobs[0].Pages[0]);
        WindowTests.Close(window);
    }

    private static async Task<(int Width, int Height, bool[] Dark)> DotsAsync(ItemDto item, LabelFormat format)
    {
        var (pixels, size) = PrintPages.Decode(await LabelService.RenderAsync(item, format, 300));
        return (size.Width, size.Height, [.. Enumerable.Range(0, size.Width * size.Height).Select(dot => pixels[dot * 4] + pixels[(dot * 4) + 1] + pixels[(dot * 4) + 2] < 384)]);
    }

    /// <summary>The dark and light runs of a row, from the first dark dot to the last one.</summary>
    private static List<(int Start, int Length)> ReadRow((int Width, int Height, bool[] Dark) dots, int y)
    {
        var row = dots.Dark.AsSpan(y * dots.Width, dots.Width);
        var (first, last) = (row.IndexOf(true), row.LastIndexOf(true));
        List<(int, int)> runs = [];
        for (var x = first; x >= 0 && x <= last;)
        {
            var end = x;
            while (end <= last && row[end] == row[x])
            {
                end++;
            }

            runs.Add((x, end - x));
            x = end;
        }

        return runs;
    }
}
