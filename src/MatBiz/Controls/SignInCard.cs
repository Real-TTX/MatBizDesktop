using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>The card "Dein Code" while a person is in the browser for a sign-in (at a MatBiz server or at MatCloud): the code to compare, the page once more, and "Abbrechen".</summary>
public sealed class SignInCard : UserControl
{
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap };
    private string? _page;

    /// <param name="cancel">What "Abbrechen" does.</param>
    public SignInCard(Action cancel)
    {
        IsVisible = false;
        OpenPageButton.Click += (_, _) =>
        {
            if (_page is { } page)
            {
                Ui.OpenExternal(page);
            }
        };
        CancelButton.Click += (_, _) => cancel();
        AutomationProperties.SetLiveSetting(CodeText, AutomationLiveSetting.Polite);
        CodeText.Use(TextBlock.ForegroundProperty, "Mat.AccentText");
        Content = new Border
        {
            Padding = new Thickness(24, 20),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = T("Dein Code", "Your code") }.Themed("MatText.SectionTitle"),
                    CodeText,
                    _text,
                    new MatActionBar { Margin = new Thickness(0, 6, 0, 0), Children = { OpenPageButton, CancelButton } },
                },
            },
        }.Themed("MatCard");
    }

    internal Button OpenPageButton { get; } = new() { Content = new MatIconLabel("external", T("Seite noch einmal öffnen", "Open the page again")) };

    internal Button CancelButton { get; } = new() { Content = new MatIconLabel("x", T("Abbrechen", "Cancel")) };

    /// <summary>The code of a sign-in, as the browser shows it too.</summary>
    internal SelectableTextBlock CodeText { get; } = new() { FontSize = 36, FontWeight = FontWeight.SemiBold, LetterSpacing = 2 };

    /// <summary>A sign-in begins: the code comes in a moment.</summary>
    /// <param name="sentence">Who is asked for it.</param>
    public void Begin(string sentence)
    {
        _page = null;
        CodeText.Text = "–";
        _text.Text = sentence;
        OpenPageButton.IsEnabled = false;
        IsVisible = true;
    }

    /// <summary>The code is there. Nothing happens when the sign-in was cancelled meanwhile.</summary>
    public void ShowCode(string code, string page)
    {
        if (!IsVisible)
        {
            return;
        }

        _page = page;
        CodeText.Text = code;
        _text.Text = T("Erlaube diesen Computer im Browser, wenn dort derselbe Code steht.", "Allow this computer in the browser if it shows the same code.");
        OpenPageButton.IsEnabled = true;
    }

    public void End()
    {
        _page = null;
        IsVisible = false;
    }
}
