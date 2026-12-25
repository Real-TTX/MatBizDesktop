using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MatBiz.Controls;
using MatDesktop;

namespace MatBiz.Dialogs;

/// <summary>A question that wants a line of text (the reason of a cancellation). Null: the person thought better of it.</summary>
internal sealed class AskTextDialog : MatWindow
{
    private readonly TextBox _text = new();
    private string? _answer;

    private AskTextDialog(string title, string message, string label, string confirmText, bool isRequired, bool isDestructive)
    {
        (Title, Message) = (title, message);
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");
        AutomationProperties.SetName(_text, label);
        ConfirmButton = Ui.Button(isDestructive ? "x-circle" : "check", confirmText, isDestructive ? "MatButton.Danger" : "MatButton.Primary");
        ConfirmButton.IsDefault = true; // the text has to be typed first, so Enter is no slip
        ConfirmButton.IsEnabled = !isRequired;
        ConfirmButton.Click += (_, _) => Answer(_text.Text ?? "");
        _text.TextChanged += (_, _) => ConfirmButton.IsEnabled = !isRequired || !string.IsNullOrWhiteSpace(_text.Text);
        var cancel = Ui.Button("x", T("Abbrechen", "Cancel"));
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Close();
        var heading = new TextBlock { Text = title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) }.Themed("MatText.Muted");
        var field = new MatFormField { Label = label, Content = _text, Margin = new Thickness(0, 0, 0, 18) };
        Content = new StackPanel { Margin = new Thickness(24, 22), Children = { heading, text, field, new ActionBar { Children = { ConfirmButton, cancel } } } };
        Opened += (_, _) =>
        {
            Current = this;
            _text.Focus();
        };
        Closed += (_, _) => Current = Current == this ? null : Current;
    }

    /// <summary>The question shown now (tests answer it).</summary>
    internal static AskTextDialog? Current { get; private set; }

    internal TextBox TextField => _text;

    internal Button ConfirmButton { get; }

    internal string Message { get; }

    /// <summary>Answers as the buttons would; null: cancelled (tests).</summary>
    internal void Answer(string? text)
    {
        _answer = text;
        Close();
    }

    /// <summary>Asks; the text (empty when it need not be given), or null.</summary>
    public static async Task<string?> AskAsync(Window? owner, string title, string message, string label, string confirmText, bool isRequired, bool isDestructive = false)
    {
        var dialog = new AskTextDialog(title, message, label, confirmText, isRequired, isDestructive);
        if (owner is { IsVisible: true })
        {
            await dialog.ShowDialog(owner);
        }
        else
        {
            var closed = new TaskCompletionSource();
            dialog.Closed += (_, _) => closed.TrySetResult();
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Show();
            await closed.Task;
        }

        return dialog._answer;
    }
}
