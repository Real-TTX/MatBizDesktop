using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MatBiz.Platform;

/// <summary>
/// When the key that is being handled was pressed, as the system wrote it down. The clock of the program would not do: after a moment in which the window did nothing, everything somebody typed
/// meanwhile comes at once and would look as fast as a scanner.
/// </summary>
internal static partial class KeyClock
{
    private static int _last;
    private static long _total;
    private static readonly Lazy<(nint App, nint CurrentEvent, nint Timestamp)> Mac = new(() =>
        (Send(Class("NSApplication"), Selector("sharedApplication")), Selector("currentEvent"), Selector("timestamp")));

    /// <summary>Tests: in place of the system (null: the system).</summary>
    internal static Func<TimeSpan>? ForTests { get; set; }

    /// <summary>So coarse is the time: Windows counts in steps of its clock, and two keys a moment apart may be a whole step apart.</summary>
    public static TimeSpan Grain => ForTests is null && OperatingSystem.IsWindows() ? TimeSpan.FromMilliseconds(16) : TimeSpan.Zero;

    public static TimeSpan Now
    {
        get
        {
            if (ForTests is { } clock)
            {
                return clock();
            }

            if (OperatingSystem.IsWindows())
            {
                var time = GetMessageTime();
                _total += unchecked(time - _last); // it starts again after 49 days
                _last = time;
                return TimeSpan.FromMilliseconds(_total);
            }

            if (OperatingSystem.IsMacOS() && Send(Mac.Value.App, Mac.Value.CurrentEvent) is var current && current != 0)
            {
                return TimeSpan.FromSeconds(SendForTime(current, Mac.Value.Timestamp));
            }

            return Stopwatch.GetElapsedTime(0);
        }
    }

    [LibraryImport("user32.dll")]
    private static partial int GetMessageTime();

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Class(string name);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Selector(string name);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);

    [LibraryImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static partial double SendForTime(nint receiver, nint selector);
}
