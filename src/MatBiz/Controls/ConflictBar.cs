using Avalonia;
using Avalonia.Controls;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>
/// "Dieser Datensatz wurde inzwischen geändert." with "Neu laden": what a form shows when somebody else was faster. Nothing was overwritten and nothing typed is lost; the person decides when the
/// newer state takes the place of the input.
/// </summary>
internal sealed class ConflictBar : UserControl
{
    private readonly MatInfoBar _message = new();
    private Func<Task>? _reload;

    public ConflictBar()
    {
        IsVisible = false;
        Margin = new Thickness(0, 0, 0, MatTokens.Size.Space3);
        ReloadButton = Ui.Button("refresh", T("Neu laden", "Reload"));
        ReloadButton.Margin = new Thickness(MatTokens.Size.Space3, 0, 0, 0);
        ReloadButton.Click += async (_, _) =>
        {
            if (_reload is { } reload)
            {
                Hide();
                await reload();
            }
        };
        Content = new DockPanel { Children = { Ui.Docked(ReloadButton, Dock.Right), _message } };
    }

    internal Button ReloadButton { get; }

    /// <summary>What it says; null while it is hidden.</summary>
    internal string? Text => IsVisible ? _message.Text : null;

    public void Show(string message, Func<Task> reload)
    {
        _reload = reload;
        _message.Show(message, MatInfoSeverity.Warning);
        IsVisible = true;
    }

    public void Hide()
    {
        _message.Hide();
        IsVisible = false;
    }
}
