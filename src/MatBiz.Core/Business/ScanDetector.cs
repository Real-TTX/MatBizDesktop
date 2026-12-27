using System.Text;

namespace MatBiz.Core.Business;

/// <summary>What became of a key.</summary>
public enum ScanKey
{
    /// <summary>It was typed and goes where it was going.</summary>
    Passes = 0,

    /// <summary>It is kept back: it may belong to a scan.</summary>
    Held = 1,

    /// <summary>It was the Enter of a scan, and no Enter for the page.</summary>
    Scan = 2,
}

/// <summary>
/// Tells a scanner that works as a keyboard from a person who types: at least so many letters, each less than a moment after the one before, and Enter as fast at the end. It keeps the letters while they
/// could be a scan and gives them back when they are not one (<see cref="Typed"/>), so a scan never gets into the field that has the keyboard, and nothing somebody typed is lost.
/// <para>It knows no clock: every key comes with its time, and whoever feeds it calls <see cref="Release"/> when no key follows.</para>
/// </summary>
public sealed class ScanDetector(TimeSpan gap, int shortest)
{
    /// <summary>What ends a scan.</summary>
    public const char Enter = '\r';

    /// <summary>No code on goods is longer; a flood of keys is something else.</summary>
    public const int Longest = 120;

    /// <summary>
    /// A scan begins after so long a silence. Nobody changes from the keyboard to the scanner faster, and the rest of a scan that stuttered is not taken for a code of its own.
    /// </summary>
    public static readonly TimeSpan Calm = TimeSpan.FromMilliseconds(100);

    private readonly StringBuilder _held = new();
    private TimeSpan? _last;

    /// <summary>A code was scanned.</summary>
    public event Action<string>? Scanned;

    /// <summary>These letters were kept back and are none of a scan: they belong into the field. They come before the key that is being fed.</summary>
    public event Action<string>? Typed;

    /// <summary>Letters are kept back.</summary>
    public bool IsHolding => _held.Length > 0;

    /// <summary>The next key.</summary>
    /// <param name="key">The letter, or <see cref="Enter"/>.</param>
    /// <param name="time">When it was pressed.</param>
    public ScanKey Feed(char key, TimeSpan time)
    {
        var since = _last is { } last ? time - last : TimeSpan.MaxValue;
        var isFast = since >= TimeSpan.Zero && since < gap;
        if (key == Enter)
        {
            _last = null; // the next scan may follow at once
            if (isFast && _held.Length >= shortest)
            {
                var code = _held.ToString();
                _held.Clear();
                Scanned?.Invoke(code);
                return ScanKey.Scan;
            }

            Release();
            return ScanKey.Passes;
        }

        if (IsHolding && (!isFast || _held.Length >= Longest))
        {
            Release();
        }

        _last = time;
        if (!IsHolding && since < Calm)
        {
            return ScanKey.Passes; // in the middle of typing
        }

        _held.Append(key);
        return ScanKey.Held;
    }

    /// <summary>No key follows, or something else happened (an arrow, a click): what is held was typed.</summary>
    public void Release()
    {
        if (IsHolding)
        {
            var typed = _held.ToString();
            _held.Clear();
            Typed?.Invoke(typed);
        }
    }

    /// <summary>Forgets what is held: the page the letters were for is gone.</summary>
    public void Forget() => _held.Clear();
}
