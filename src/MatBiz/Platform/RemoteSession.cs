using System.Runtime.InteropServices;

namespace MatBiz.Platform;

/// <summary>Whether somebody works at this computer over a remote desktop of Windows. Asked each time: a session goes from the desk to the way home and back.</summary>
internal static partial class RemoteSession
{
    private const int SmRemoteSession = 0x1000;

    /// <summary>The tests say it themselves.</summary>
    internal static bool? ForTests { get; set; }

    public static bool IsOne() => ForTests ?? (OperatingSystem.IsWindows() && GetSystemMetrics(SmRemoteSession) != 0);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);
}
