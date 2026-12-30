using Avalonia.Controls;
using Avalonia.Input;

namespace MatBiz;

/// <summary>
/// The menu "Fenster" in the menu bar of macOS: every window of MatBiz, the one in front with a tick. The bar shows the menu of the window in front, so each window has its own copy. "Schließen"
/// names its key: the window takes ⌘W itself as well (<see cref="Shortcuts"/>), and closing a window that closes or asks already does nothing more.
/// </summary>
internal static class WindowMenu
{
    /// <summary>Gives the main window and every one beside it the menu, and keeps it up to date.</summary>
    public static void Install(MainWindow main)
    {
        Fill();
        main.Sides.Changed += (_, _) => Fill();

        void Fill()
        {
            foreach (var window in main.Sides.Open.Prepend<PageWindow>(main))
            {
                NativeMenu.SetMenu(window, For(window));
            }
        }
    }

    /// <summary>The menu of one window.</summary>
    internal static NativeMenu For(PageWindow window)
    {
        var entries = new NativeMenu();
        entries.Add(Item(T("Im Dock ablegen", "Minimise"), () => window.WindowState = WindowState.Minimized));
        var close = Item(T("Schließen", "Close"), window.Close);
        close.Gesture = new KeyGesture(Key.W, KeyModifiers.Meta);
        entries.Add(close);
        entries.Add(new NativeMenuItemSeparator());
        foreach (var one in window.Main.Sides.Open.Prepend<PageWindow>(window.Main))
        {
            var item = Item(one.Title ?? "", one.BringForward);
            (item.ToggleType, item.IsChecked) = (NativeMenuItemToggleType.CheckBox, one == window);
            entries.Add(item);
        }

        var menu = new NativeMenu();
        menu.Add(new NativeMenuItem(T("Fenster", "Window")) { Menu = entries });
        return menu;
    }

    private static NativeMenuItem Item(string title, Action does)
    {
        var item = new NativeMenuItem(title);
        item.Click += (_, _) => does();
        return item;
    }
}
