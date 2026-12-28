using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MatDesktop;
using MatBiz.Controls;

namespace MatBiz.Dialogs;

/// <summary>A yes/no question (reset the settings, delete something). Buttons from positive to negative; Esc cancels.</summary>
public sealed class ConfirmDialog : MatWindow
{
    private bool _confirmed;

    private ConfirmDialog(string title, string message, string confirmText, bool isDestructive, bool hasCancel, string? icon = null, (string Text, string Address)? link = null)
    {
        Title = title;
        Message = message;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this.Use(BackgroundProperty, "Mat.Surface");

        var confirm = new Button
        {
            Content = new IconLabel { Icon = icon ?? (isDestructive ? "trash" : "check"), Text = confirmText },
            IsDefault = !isDestructive,
            Theme = Ui.Theme(isDestructive ? "MatButton.Danger" : "MatButton.Primary"),
        };
        confirm.Click += (_, _) =>
        {
            _confirmed = true;
            Close();
        };

        var actions = new ActionBar { Children = { confirm } };
        if (hasCancel)
        {
            var cancel = new Button { Content = new IconLabel { Icon = "x", Text = T("Abbrechen", "Cancel") }, IsCancel = true, IsDefault = isDestructive };
            cancel.Click += (_, _) => Close();
            actions.Children.Add(cancel);
        }

        if (link is { } page)
        {
            // it answers nothing: the page opens in the browser and the question stays
            LinkButton = Ui.Button("external", page.Text);
            LinkButton.Click += (_, _) => Ui.OpenExternal(page.Address);
            actions.Children.Add(LinkButton);
            Width = 520;
        }

        var heading = new TextBlock { Text = title, FontSize = MatTokens.Type.FsLg, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap };
        var text = new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 22) }.Use(SelectableTextBlock.ForegroundProperty, "Mat.TextMuted");

        Content = new StackPanel { Margin = new Thickness(24, 22), Children = { heading, text, actions } };
        Opened += (_, _) =>
        {
            Current = this;
            (hasCancel && isDestructive ? actions.Children[1] : confirm).Focus();
        };
        Closed += (_, _) => Current = Current == this ? null : Current;
    }

    /// <summary>The question shown now (tests answer it).</summary>
    internal static ConfirmDialog? Current { get; private set; }

    /// <summary>The button that opens a page, null without one (tests).</summary>
    internal Button? LinkButton { get; }

    /// <summary>What the question says below its title (tests).</summary>
    internal string Message { get; }

    /// <summary>Answers the question as the buttons would (tests).</summary>
    internal void Answer(bool confirmed)
    {
        _confirmed = confirmed;
        Close();
    }

    /// <summary>
    /// Asks the question; true when the user confirmed. <paramref name="icon"/> is the one of the confirming button (a check or the bin without it), <paramref name="link"/> a button that
    /// opens a page about the question. <paramref name="answer"/> answers it when nobody did before.
    /// </summary>
    public static Task<bool> AskAsync(Window? owner, string title, string message, string confirmText, bool isDestructive = false, string? icon = null, (string Text, string Address)? link = null,
        Task<bool>? answer = null)
    {
        var dialog = new ConfirmDialog(title, message, confirmText, isDestructive, hasCancel: true, icon, link);
        if (answer is not null)
        {
            dialog.Opened += async (_, _) =>
            {
                var closed = new TaskCompletionSource();
                dialog.Closed += (_, _) => closed.TrySetResult();
                if (await Task.WhenAny(answer, closed.Task) == answer)
                {
                    dialog.Answer(await answer);
                }
            };
        }

        return ShowAsync(dialog, owner);
    }

    /// <summary>A message with only an "OK" button.</summary>
    public static Task ShowMessageAsync(Window? owner, string title, string message) =>
        ShowAsync(new ConfirmDialog(title, message, "OK", isDestructive: false, hasCancel: false), owner);

    private static async Task<bool> ShowAsync(ConfirmDialog dialog, Window? owner)
    {
        if (owner is { IsVisible: true })
        {
            await dialog.ShowDialog(owner);
            return dialog._confirmed;
        }

        // No visible window (tray): an own window in the middle of the screen.
        var closed = new TaskCompletionSource();
        dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dialog.Topmost = true;
        dialog.ShowInTaskbar = true;
        dialog.Closed += (_, _) => closed.TrySetResult();
        dialog.Show();
        dialog.Activate();
        await closed.Task;
        return dialog._confirmed;
    }
}
