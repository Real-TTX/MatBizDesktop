using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using MatBiz.Contracts.Documents;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Business;
using MatBiz.Domain;
using MatBiz.Domain.Documents;
using MatDesktop;

namespace MatBiz;

/// <summary>
/// The paper of a document of the sample company, for the pictures and the tests: there is no server that could draw it. It looks like a page of MatBiz, but it is none: a real document is always
/// drawn by the server.
/// </summary>
internal static class SamplePaper
{
    private const double Width = 595;
    private const double Height = 842;

    // whoever asks does it on a thread of its own: everything here can be used from any of them
    // paper is white and its ink black in the dark look too: these are no colours of the window
    private static readonly IImmutableBrush Paper = (IImmutableBrush)Brush.Parse("White");
    private static readonly IImmutableBrush Ink = (IImmutableBrush)Brush.Parse("Black");
    private static readonly IImmutableBrush Pale = (IImmutableBrush)Brush.Parse("DimGray");
    private static readonly IImmutableBrush Rule = (IImmutableBrush)Brush.Parse("Silver");

    /// <summary>From now on the sample company has pictures of its pages.</summary>
    public static void Use() => SampleAnswers.Paper = (document, _, dpi) => Draw(document, dpi);

    internal static byte[] Draw(DocumentDto document, int dpi)
    {
        var scale = dpi / 72.0;
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)(Width * scale), (int)(Height * scale)), new Vector(96, 96));
        using (var context = bitmap.CreateDrawingContext())
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            Draw(context, document);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream);
        return stream.ToArray();
    }

    private static void Draw(DrawingContext context, DocumentDto document)
    {
        context.FillRectangle(Paper, new Rect(0, 0, Width, Height));
        const double left = 62;
        const double right = Width - 56;
        Text(context, SampleCompany.Name, left, 40, 15, isBold: true);
        Text(context, $"{SampleCompany.Name} · Hafenstraße 12 · 20457 Hamburg", left, 116, 6.5, Pale);
        var y = 132.0;
        foreach (var line in new[] { document.BillingAddress?.Name, document.BillingAddress?.NameLine2, document.BillingAddress?.Street, $"{document.BillingAddress?.PostalCode} {document.BillingAddress?.City}" }.Where(line => !string.IsNullOrWhiteSpace(line)))
        {
            Text(context, line!, left, y, 9.5);
            y += 13;
        }

        Text(context, $"{DocumentService.NameOf(document.TypeId, document.Kind)} {document.Number ?? T("(Entwurf)", "(draft)")}", left, 236, 15, isBold: true);
        Text(context, $"{T("Datum", "Date")} {Day(document.DocumentDate)}", right, 240, 9, isRight: true);
        Text(context, document.Subject ?? "", left, 260, 10, Pale);
        double[] columns = [left, left + 26, 350, 400, 470, right];
        Text(context, "Pos.", columns[0], 292, 8, Pale);
        Text(context, T("Bezeichnung", "Description"), columns[1], 292, 8, Pale);
        Text(context, T("Menge", "Quantity"), columns[3], 292, 8, Pale, isRight: true);
        Text(context, T("Preis", "Price"), columns[4], 292, 8, Pale, isRight: true);
        Text(context, T("Gesamt", "Total"), columns[5], 292, 8, Pale, isRight: true);
        context.DrawLine(new ImmutablePen(Rule, 0.8), new Point(left, 306), new Point(right, 306));
        y = 314;
        foreach (var line in document.Lines)
        {
            Text(context, line.Position.ToString(CultureInfo.InvariantCulture), columns[0], y, 9);
            Text(context, line.Name, columns[1], y, 9);
            if (line.Kind == DocumentLineKind.Item)
            {
                Text(context, $"{line.Quantity:0.##} {line.Unit}", columns[3], y, 9, isRight: true);
                Text(context, Amount(line.UnitPrice), columns[4], y, 9, isRight: true);
                Text(context, Amount(line.Amount), columns[5], y, 9, isRight: true);
            }

            y += 19;
        }

        context.DrawLine(new ImmutablePen(Rule, 0.8), new Point(left, y + 2), new Point(right, y + 2));
        y += 12;
        void Sum(string label, decimal value, bool isBold = false)
        {
            Text(context, label, 400, y, 9, isRight: false, isBold: isBold);
            Text(context, Amount(value), right, y, 9, isRight: true, isBold: isBold);
            y += 15;
        }

        Sum(T("Netto", "Net"), document.Totals.Net);
        foreach (var tax in document.Totals.TaxLines.Where(tax => tax.Percent != 0))
        {
            Sum($"{tax.Percent:0.#} % {T("USt", "VAT")}", tax.Tax);
        }

        Sum($"{T("Gesamt", "Total")} {document.Currency}", document.Totals.Gross, isBold: true);
        y += 14;
        foreach (var words in document.Notes.Select(note => note.Text).Append(document.ClosingText).Where(words => !string.IsNullOrWhiteSpace(words)))
        {
            y += Text(context, words!, left, y, 9) + 6;
        }

        Text(context, $"{SampleCompany.Name} · Hafenstraße 12 · 20457 Hamburg · DE123456789", left, Height - 48, 7, Pale);
    }

    private static double Text(DrawingContext context, string words, double x, double y, double size, IBrush? brush = null, bool isRight = false, bool isBold = false)
    {
        var text = new FormattedText(words, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, isBold ? FontWeight.SemiBold : FontWeight.Normal), size, brush ?? Ink)
        {
            MaxTextWidth = isRight ? 200 : Math.Max(60, Width - 56 - x),
        };
        context.DrawText(text, new Point(isRight ? x - text.WidthIncludingTrailingWhitespace : x, y));
        return text.Height;
    }

    private static string Day(DateOnly day) => day.ToString(CoreLanguage.IsGerman ? "dd.MM.yyyy" : "dd/MM/yyyy", CultureInfo.InvariantCulture);

    private static string Amount(decimal value) => value.ToString("N2", CultureInfo.GetCultureInfo(CoreLanguage.IsGerman ? "de-DE" : "en-GB"));
}
