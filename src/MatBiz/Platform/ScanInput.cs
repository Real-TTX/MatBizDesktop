using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MatBiz.Core.Business;

namespace MatBiz.Platform;

/// <summary>
/// The keys of a window on their way through the <see cref="ScanDetector"/>, before anything else sees them. What it holds back and gives back goes into the field it was typed in, in the same order,
/// a few hundredths of a second later. A scan goes to the page that was open at its first letter, and to no other: when the page changes in the middle of it, the rest is nobody's.
/// </summary>
internal sealed class ScanInput
{
    private readonly TopLevel _window;
    private readonly Func<object?> _page;
    private readonly DispatcherTimer _quiet = new(DispatcherPriority.Background); // after the keys that wait already
    private readonly HashSet<PhysicalKey> _down = [];
    private ScanDetector _detector = null!;
    private Interactive? _target;
    private object? _scannedOn;
    private bool _isGivingBack;
    private bool _isRepeat;
    private TimeSpan _silence;
    private TimeSpan _gap;
    private (object Page, TimeSpan At)? _last; // the letter before, and the page it was meant for
    private bool _isCutOff; // the page changed in the middle of a scan

    /// <summary>Tests: so long no key has to follow before the letters go into their field, however slow the test is.</summary>
    internal static TimeSpan? SilenceForTests { get; set; }

    /// <param name="window">The window.</param>
    /// <param name="page">The page that takes a scan now; null: none does, and every key goes its way.</param>
    /// <param name="scanned">A code was scanned on a page that is still open.</param>
    public ScanInput(TopLevel window, Func<object?> page, Action<object, string> scanned)
    {
        (_window, _page) = (window, page);
        Scanned = scanned;
        Configure();
        _quiet.Tick += (_, _) =>
        {
            _quiet.Stop();
            _detector.Release();
        };
        window.AddHandler(InputElement.TextInputEvent, OnText, RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.KeyUpEvent, (_, e) => _down.Remove(e.PhysicalKey), RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerPressedEvent, (_, _) => _detector.Release(), RoutingStrategies.Tunnel);
    }

    private Action<object, string> Scanned { get; }

    /// <summary>Takes the bounds from the settings.</summary>
    public void Configure()
    {
        _detector?.Release();
        var settings = SettingsService.Get();
        var gap = TimeSpan.FromMilliseconds(settings.ScanGapMilliseconds) + KeyClock.Grain;
        _gap = gap;
        _silence = gap + TimeSpan.FromMilliseconds(5);
        _detector = new ScanDetector(gap, settings.ScanShortestCode);
        _detector.Typed += GiveBack;
        _detector.Scanned += code =>
        {
            _quiet.Stop();
            if (_scannedOn is { } page && ReferenceEquals(page, _page()))
            {
                Scanned(page, code);
            }
        };
    }

    /// <summary>The window lost the keyboard: no key follows.</summary>
    public void Leave()
    {
        _detector.Release();
        _down.Clear();
    }

    /// <summary>A key before the window sees it; true: it belongs to a scan and is nobody's any more.</summary>
    public bool TakesKey(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        _isRepeat = !_down.Add(e.PhysicalKey) && e.PhysicalKey != PhysicalKey.None; // a scanner lets go of every key
        if (e.Key is Key.Enter or Key.Space && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && !_isRepeat && IsRestOfAnother())
        {
            _isCutOff &= e.Key != Key.Enter;
            _last = _isCutOff ? _last : null;
            return true;
        }

        if (_page() is null)
        {
            _detector.Release();
            return false;
        }

        switch (e.Key)
        {
            case Key.Enter when e.KeyModifiers == KeyModifiers.None && !_isRepeat:
                _last = null;
                return Feed(ScanDetector.Enter, e.Source) == ScanKey.Scan;
            case Key.Space when _detector.IsHolding && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && !_isRepeat:
                return Feed(' ', e.Source) == ScanKey.Held; // else it would press the button that has the keyboard
            case Key.Back or Key.Delete or Key.Tab or Key.Escape or Key.Enter or Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown:
            case >= Key.F1 and <= Key.F24:
            case var _ when IsCommand(e): // Ctrl+A and Alt+S are meant for what was typed before them
                _detector.Release();
                return false;
            default:
                return false;
        }
    }

    private static bool IsCommand(KeyEventArgs e) => e.Key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
        && (e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control) != e.KeyModifiers.HasFlag(KeyModifiers.Alt)); // both together are AltGr and write a letter

    private void OnText(object? sender, TextInputEventArgs e)
    {
        if (_isGivingBack)
        {
            return;
        }

        if (!_isRepeat && IsRestOfAnother())
        {
            e.Handled = true;
            return;
        }

        if (_page() is null || _isRepeat || e.Text is not { Length: 1 } text || char.IsControl(text[0])) // several letters at once come from an input method, never from a scanner
        {
            _detector.Release();
            return;
        }

        e.Handled = Feed(text[0], e.Source) == ScanKey.Held;
    }

    /// <summary>This key follows the letter before it as only a scanner does, and that one was meant for a page that is not open any more.</summary>
    private bool IsRestOfAnother()
    {
        var now = KeyClock.Now;
        if (_last is not { } last || now < last.At || now - last.At > _gap)
        {
            (_isCutOff, _last) = (false, null);
            return false;
        }

        if (!_isCutOff && ReferenceEquals(last.Page, _page()))
        {
            return false;
        }

        _detector.Release();
        (_isCutOff, _last) = (true, last with { At = now });
        return true;
    }

    private ScanKey Feed(char key, object? source)
    {
        if (key != ScanDetector.Enter && _page() is { } page)
        {
            _last = (page, KeyClock.Now);
        }

        if (_detector.IsHolding && !ReferenceEquals(source, _target))
        {
            _detector.Release(); // into the field it was typed in
        }

        var wasHolding = _detector.IsHolding;
        if (!wasHolding)
        {
            _target = source as Interactive;
        }

        var became = _detector.Feed(key, KeyClock.Now);
        if (became == ScanKey.Held)
        {
            if (!wasHolding || !_quiet.IsEnabled)
            {
                _scannedOn = _page();
            }

            _target = source as Interactive;
            _quiet.Stop();
            _quiet.Interval = SilenceForTests ?? _silence;
            _quiet.Start();
        }

        return became;
    }

    private void GiveBack(string text)
    {
        _quiet.Stop();
        if (_target is not Visual { IsEffectivelyVisible: true } visual || TopLevel.GetTopLevel(visual) != _window)
        {
            return; // the field is gone
        }

        _isGivingBack = true;
        try
        {
            foreach (var letter in text)
            {
                _target.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Source = _target, Text = letter.ToString() });
            }
        }
        finally
        {
            _isGivingBack = false;
        }
    }
}
