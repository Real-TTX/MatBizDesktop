using Avalonia.Input;

namespace MatBiz;

/// <summary>What a key of a window with pages does.</summary>
internal enum ShellCommand
{
    None,
    Today,
    Search,
    Settings,
    FoldMenu,
    Back,
    NewWindow,
    CloseWindow,
}

/// <summary>
/// The keys of the windows with pages: Ctrl on Windows, ⌘ on macOS. The modifiers must be these and no others: AltGr is Ctrl+Alt on Windows and types letters.
/// </summary>
internal static class Shortcuts
{
    public static ShellCommand Of(Key key, PhysicalKey physical, KeyModifiers modifiers, bool isMac)
    {
        if (modifiers == (isMac ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            return key switch
            {
                Key.D1 or Key.NumPad1 => ShellCommand.Today,
                Key.F => ShellCommand.Search,
                Key.OemComma => ShellCommand.Settings,
                Key.B => ShellCommand.FoldMenu,
                Key.W => ShellCommand.CloseWindow,
                Key.OemOpenBrackets when isMac => ShellCommand.Back,
                _ when isMac && physical == PhysicalKey.BracketLeft => ShellCommand.Back, // a German keyboard has another letter on this key
                _ => ShellCommand.None,
            };
        }

        if (modifiers == ((isMac ? KeyModifiers.Meta : KeyModifiers.Control) | KeyModifiers.Shift))
        {
            return key == Key.O ? ShellCommand.NewWindow : ShellCommand.None;
        }

        return !isMac && modifiers == KeyModifiers.Alt && key == Key.Left ? ShellCommand.Back : ShellCommand.None;
    }

    /// <summary>The key as it is named in a tooltip: "Strg+F", "⌘+F".</summary>
    public static string Name(string key) => $"{Ui.CommandKey.Name}+{key}";
}
