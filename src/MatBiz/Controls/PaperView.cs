using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>
/// The paper of a document as the server draws it: its pages as pictures, one below the other on a grey desk, so what a person sees is what the customer gets. A page is never stretched, it keeps its
/// shape and takes the width that is there.
/// </summary>
internal sealed class PaperView : UserControl
{
    private readonly StackPanel _pages = new() { Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24) };
    private readonly TextBlock _message = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24, 40), TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted");
    private long _asked;

    public PaperView()
    {
        var desk = new Border { Child = new Panel { Children = { _message, _pages } } }.Use(Border.BackgroundProperty, "Mat.Surface3");
        Content = new ScrollViewer { Content = desk, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = true };
        AutomationProperties.SetName(this, T("Vorschau", "Preview"));
    }

    /// <summary>The largest width of a page.</summary>
    public double PageWidth { get; set; } = 760;

    public int PageCount { get; private set; }

    /// <summary>The line below the last page of a document that has more of them than are drawn; null: these are all.</summary>
    internal string? More => (_pages.Children.LastOrDefault() as TextBlock)?.Text;

    /// <summary>What it says in place of pages; null: the pages are there.</summary>
    internal string? Message => _message.IsVisible ? _message.Text : null;

    /// <summary>
    /// Shows the pages <paramref name="ask"/> brings; a later call wins over one that is still on its way. The pages from before stay until the new ones are there. Says what came of it; null: a later
    /// call did win.
    /// </summary>
    public async Task<AnswerState?> ShowAsync(Func<Task<ServerAnswer<DocumentSheets>>> ask)
    {
        ArgumentNullException.ThrowIfNull(ask);
        var ticket = ++_asked;
        if (_pages.Children.Count == 0)
        {
            Say(T("Vorschau wird gezeichnet …", "Drawing the preview …"));
        }

        var answer = await ask();
        if (ticket != _asked)
        {
            return null;
        }

        if (answer.Value is not { } sheets)
        {
            Clear();
            Say(answer.State == AnswerState.Missing ? T("Der Server hat keine Vorschau.", "The server has no preview.") : T("Die Vorschau braucht den Server.", "The preview needs the server."));
            return answer.State;
        }

        Clear();
        foreach (var page in sheets.Images.Select(Picture).OfType<Bitmap>())
        {
            _pages.Children.Add(Sheet(page, PageWidth));
        }

        PageCount = _pages.Children.Count;
        if (PageCount == 0)
        {
            Say(T("Die Vorschau lässt sich nicht anzeigen.", "The preview can’t be shown."));
        }
        else if (sheets.Pages > sheets.Images.Count)
        {
            _pages.Children.Add(new TextBlock { Text = T("Weitere Seiten stehen in der PDF-Datei.", "More pages are in the PDF file."), HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted"));
        }

        return answer.State;
    }

    public void Clear()
    {
        PageCount = 0;
        _pages.Children.Clear();
        _message.IsVisible = false;
    }

    /// <summary>A page with a line around it; the paper is white in the dark look too.</summary>
    internal static Border Sheet(Bitmap page, double width)
    {
        var image = new Image { Source = page, Stretch = Stretch.Uniform, MaxWidth = width };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        return new Border { Child = image, BorderThickness = new Thickness(1) }.Use(Border.BorderBrushProperty, "Mat.BorderStrong");
    }

    /// <summary>The picture; null when the server sent something else.</summary>
    internal static Bitmap? Picture(byte[] content)
    {
        try
        {
            using var stream = new MemoryStream(content);
            return new Bitmap(stream);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private void Say(string message) => (_message.Text, _message.IsVisible) = (message, true);
}
