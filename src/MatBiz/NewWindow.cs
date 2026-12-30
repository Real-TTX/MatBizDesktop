using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MatDesktop;

namespace MatBiz;

/// <summary>"In neuem Fenster öffnen" with the mouse: in the menu of the right button, and as a click with Ctrl (⌘ on macOS). The key for it is in <see cref="Shortcuts"/>.</summary>
internal static class NewWindow
{
    public static string Title => T("In neuem Fenster öffnen", "Open in a new window");

    /// <summary>For the rows of a table.</summary>
    public static void OfferFor<T>(Control page, MatTable<T> table, Func<T, PageSubject> subjectOf)
        where T : class
    {
        Offer(table.List, source => (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is T row ? () =>
        {
            table.SelectedItem = row;
            Open(page, subjectOf(row));
        } : null, () => table.SelectedItem is { } chosen ? () => Open(page, subjectOf(chosen)) : null);
    }

    /// <summary>For one button that stands for a record.</summary>
    public static void OfferFor(Control button, PageSubject subject) => Offer(button, _ => () => Open(button, subject), () => () => Open(button, subject));

    /// <summary>For the entries of the menu that have a page of this client.</summary>
    public static void OfferFor(MatNav menu, MainWindow window) => Offer(menu,
        source => (source as Visual)?.FindAncestorOfType<MatNavItem>(includeSelf: true) is { Key: { } key } && window.Sides.HasWindow(key) ? () => window.Sides.OpenList(key) : null, () => null);

    /// <summary>The record of the chosen row while the keyboard is in the rows.</summary>
    public static PageSubject? ChosenWithKeyboard<T>(MatTable<T> table, Func<T, PageSubject> subjectOf)
        where T : class => table.List.IsKeyboardFocusWithin && table.SelectedItem is { } chosen ? subjectOf(chosen) : null;

    private static void Open(Control from, PageSubject subject) => Ui.MainOf(from)?.Main.Sides.OpenRecord(subject.Type, subject.Id);

    /// <param name="area">Where the clicks come.</param>
    /// <param name="at">What to open for the element that was clicked; null: nothing stands there.</param>
    /// <param name="chosen">The same for the menu key, which has no place.</param>
    private static void Offer(Control area, Func<object?, Action?> at, Func<Action?> chosen)
    {
        area.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            if (e.KeyModifiers == Ui.CommandKey.Modifier && e.GetCurrentPoint(area).Properties.IsLeftButtonPressed && at(e.Source) is { } open)
            {
                e.Handled = true;
                open();
            }
        }, RoutingStrategies.Tunnel);
        area.AddHandler(Control.ContextRequestedEvent, (_, e) =>
        {
            if ((at(e.Source) ?? (e.TryGetPosition(area, out var _) ? null : chosen())) is { } open)
            {
                e.Handled = true;
                MenuFor(open).Open(area);
            }
        });
    }

    internal static ContextMenu MenuFor(Action open)
    {
        var item = new MenuItem { Header = Title, Icon = new MatIcon { Icon = "external", Size = 16 } };
        item.Click += (_, _) => open();
        return Last = new ContextMenu { ItemsSource = new[] { item } };
    }

    /// <summary>The menu that opened last (tests).</summary>
    internal static ContextMenu? Last { get; private set; }
}
