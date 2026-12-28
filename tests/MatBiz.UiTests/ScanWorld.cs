using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using MatBiz.Platform;

namespace MatBiz.UiTests;

/// <summary>A scanner that types into the window: real keys on their way through it, with the times of a real one.</summary>
internal static class Scanner
{
    private static TimeSpan _now = TimeSpan.FromHours(1);

    /// <summary>A code and Enter, five thousandths of a second between two keys, after a silence.</summary>
    public static void Scan(TopLevel window, string code) => Keys(window, code, TimeSpan.FromMilliseconds(5), enter: true);

    /// <summary>The same keys as a person types them.</summary>
    public static void Type(TopLevel window, string text, bool enter = true) => Keys(window, text, TimeSpan.FromMilliseconds(150), enter);

    /// <summary>The first letters of a scan; the rest has not come yet.</summary>
    public static void Begin(TopLevel window, string letters) => Keys(window, letters, TimeSpan.FromMilliseconds(5), enter: false);

    /// <summary>A code and Enter with a pause in the middle, as over Bluetooth: longer than between two keys of a scanner, and shorter than between two of a person.</summary>
    public static void Stutter(TopLevel window, string first, string rest)
    {
        Begin(window, first);
        _now += TimeSpan.FromMilliseconds(60);
        End(window, rest);
    }

    /// <summary>The rest of it, as fast as the beginning.</summary>
    public static void End(TopLevel window, string letters) => Keys(window, letters, TimeSpan.FromMilliseconds(5), enter: true, isNew: false);

    private static void Keys(TopLevel window, string text, TimeSpan gap, bool enter, bool isNew = true)
    {
        if (isNew)
        {
            _now += TimeSpan.FromSeconds(1);
        }

        var (clock, silence) = (KeyClock.ForTests, ScanInput.SilenceForTests);
        KeyClock.ForTests = () => _now;
        ScanInput.SilenceForTests = TimeSpan.FromHours(1); // a slow computer is no silence
        try
        {
            foreach (var letter in text)
            {
                var key = char.IsAsciiDigit(letter) ? PhysicalKey.Digit0 + (letter - '0') : letter == '-' ? PhysicalKey.Minus : PhysicalKey.A + (char.ToUpperInvariant(letter) - 'A');
                window.KeyPress(char.IsAsciiDigit(letter) ? Key.D0 + (letter - '0') : letter == '-' ? Key.OemMinus : Key.A + (char.ToUpperInvariant(letter) - 'A'), RawInputModifiers.None, key, letter.ToString());
                window.KeyTextInput(letter.ToString());
                window.KeyRelease(Key.None, RawInputModifiers.None, key, null);
                _now += gap;
            }

            if (enter)
            {
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                if (window.PlatformImpl is not null) // the Enter may have closed it
                {
                    window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                }
            }
        }
        finally
        {
            (KeyClock.ForTests, ScanInput.SilenceForTests) = (clock, silence);
        }
    }
}
