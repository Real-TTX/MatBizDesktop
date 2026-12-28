using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatBiz.Core.Business;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>
/// What was not printed in the background, above every page until somebody prints it again or lets it go: a notice is gone after a few seconds, and it may be switched off. The document is as it was.
/// </summary>
internal sealed class PrintFailureBar : UserControl
{
    private readonly MatInfoBar _message = new();
    private volatile bool _isQueued;

    public PrintFailureBar()
    {
        IsVisible = false;
        Margin = new Thickness(32, MatTokens.Size.Space3, 32, 0);
        RetryButton.Click += (_, _) =>
        {
            foreach (var failure in PrintQueue.Failures)
            {
                PrintQueue.Retry(failure);
            }
        };
        DropButton.Click += (_, _) =>
        {
            foreach (var failure in PrintQueue.Failures)
            {
                PrintQueue.Drop(failure);
            }
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = MatTokens.Size.Space2, Margin = new Thickness(MatTokens.Size.Space3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { RetryButton, DropButton } };
        Content = new DockPanel { Children = { Ui.Docked(buttons, Dock.Right), _message } };
        Refresh();
    }

    internal Button RetryButton { get; } = Ui.Button("print", T("Erneut drucken", "Print again"));

    internal Button DropButton { get; } = Ui.Button("x", T("Nicht drucken", "Don’t print"));

    /// <summary>What it says; null while it is hidden.</summary>
    internal string? Text => IsVisible ? _message.Text : null;

    /// <summary>Follows the queue from now on; the bar lies hidden and is never "shown" by itself, so its window says when.</summary>
    public void Follow()
    {
        PrintQueue.Changed += OnChanged;
        Cache.Changed += OnRecords;
        Refresh();
    }

    public void Unfollow()
    {
        PrintQueue.Changed -= OnChanged;
        Cache.Changed -= OnRecords;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Refresh);

    /// <summary>One from the last start has its number only when its company is open.</summary>
    private void OnRecords(object? sender, CacheChangedEventArgs e)
    {
        if (!_isQueued && PrintQueue.Failures.Count > 0)
        {
            _isQueued = true;
            Ui.Post(() =>
            {
                _isQueued = false;
                Refresh();
            });
        }
    }

    private void Refresh()
    {
        var failures = PrintQueue.Failures;
        IsVisible = failures.Count > 0;
        if (failures.Count > 0)
        {
            _message.Show(failures.Count == 1 ? F("{0} ist nicht gedruckt: {1}", "{0} is not printed: {1}", failures[0].Task.Name, failures[0].Reason)
                : F("{0} Belege sind nicht gedruckt: {1}", "{0} documents are not printed: {1}", failures.Count, failures[^1].Reason), MatInfoSeverity.Warning);
        }
    }
}
