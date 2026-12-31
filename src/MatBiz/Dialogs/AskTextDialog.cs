using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using MatBiz.Controls;
using MatBiz.Pages;
using MatDesktop;

namespace MatBiz.Dialogs;

/// <summary>A question that wants a line of text (the reason of a cancellation). Null: the person thought better of it.</summary>
internal sealed class AskTextDialog : MatWindow
{
    private readonly TextBox _text = new();
    private string? _answer;
    private bool _isAsked;

    private AskTextDialog(string title, string message, string label, string confirmText, bool isRequired, bool isDestructive, string? typed, string? error)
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
        _text.Text = typed;
        ConfirmButton.IsEnabled = !isRequired || !string.IsNullOrWhiteSpace(typed);
        ConfirmButton.Click += (_, _) => Answer(_text.Text ?? "");
        Field = new MatFormField { Label = label, Content = _text, Margin = new Thickness(0, 0, 0, 18), Error = error };
        _text.TextChanged += (_, _) =>
        {
            ConfirmButton.IsEnabled = !isRequired || !string.IsNullOrWhiteSpace(_text.Text);
            if (_text.Text != typed)
            {
                Field.Error = null; // it was about the text from before
            }
        };
        var cancel = Ui.Button("x", T("Abbrechen", "Cancel"));
        cancel.IsCancel = true;
        cancel.Click += (_, _) => Close();
        var heading = new TextBlock { Text = title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        var text = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) }.Themed("MatText.Muted");
        Content = new StackPanel { Margin = new Thickness(24, 22), Children = { heading, text, Field, new ActionBar { Children = { ConfirmButton, cancel } } } };
        Opened += (_, _) =>
        {
            Current = this;
            _text.Focus();
            _text.CaretIndex = _text.Text?.Length ?? 0;
        };
        Closed += (_, _) => Current = Current == this ? null : Current;
    }

    /// <summary>The question shown now (tests answer it).</summary>
    internal static AskTextDialog? Current { get; private set; }

    internal TextBox TextField => _text;

    internal MatFormField Field { get; }

    internal Button ConfirmButton { get; }

    internal string Message { get; }

    /// <summary>A text is typed that went nowhere yet.</summary>
    internal bool HasInput => !string.IsNullOrWhiteSpace(_text.Text);

    /// <summary>MatBiz ends: may what is typed here go? True: the question is cancelled.</summary>
    internal async Task<bool> LetGoAsync()
    {
        if (_isAsked)
        {
            return false;
        }

        (Owner as PageWindow)?.BringForward();
        _isAsked = true;
        try
        {
            if (!await FormPage.AskToDiscardAsync(this))
            {
                _text.Focus();
                return false;
            }
        }
        finally
        {
            _isAsked = false;
        }

        Answer(null);
        return true;
    }

    /// <summary>Answers as the buttons would; null: cancelled (tests).</summary>
    internal void Answer(string? text)
    {
        _answer = text;
        Close();
    }

    /// <summary>Asks; the text (empty when it need not be given), or null.</summary>
    /// <param name="owner">The window it belongs to.</param>
    /// <param name="title">The question.</param>
    /// <param name="message">What comes of it.</param>
    /// <param name="label">The name of the field.</param>
    /// <param name="confirmText">The word on the button.</param>
    /// <param name="isRequired">Without a text it cannot be confirmed.</param>
    /// <param name="isDestructive">It takes something away.</param>
    /// <param name="typed">What stands in the field already: asked once more, the text from before.</param>
    /// <param name="error">Why the server did not take that text; it stands at the field.</param>
    public static async Task<string?> AskAsync(Window? owner, string title, string message, string label, string confirmText, bool isRequired, bool isDestructive = false, string? typed = null,
        string? error = null)
    {
        var dialog = new AskTextDialog(title, message, label, confirmText, isRequired, isDestructive, typed, error);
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
