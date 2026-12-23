using MatDesktop;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// The key this computer has at each MatBiz server (<c>mbz_…</c>), in the key store of the system (MatDesktop's <see cref="MatTokenStore"/>): on Windows protected for this user, the
/// value lies in the row of the connection (<see cref="AppStore"/>), on macOS in the Keychain. Every sign-in has an id of its own, so a new key never takes the place of one that still
/// works before everything else is stored. No key ever goes into a log, a message or a picture. On macOS a call may ask the person for the Keychain: never on the UI thread.
/// </summary>
internal static class DeviceKeys
{
    /// <summary>The name of the entries in the Keychain (and part of the protection on Windows): never change it, the keys of today would be gone.</summary>
    public const string Service = "info.schmoldt.matbiz.desktop.server";

    private static MatTokenStore _store = new(Service);

    /// <summary>Stores a key; returns what the row of the connection keeps. Throws an <see cref="InvalidOperationException"/> when the system does not take it.</summary>
    public static string Save(Guid keyId, string key) => _store.IsProtected
        ? _store.Save(NameOf(keyId), key)
        : throw new InvalidOperationException("This system has no protected key store.");

    /// <summary>The key, or null when the system has it no more (another user or computer, removed from the Keychain).</summary>
    public static string? Read(Guid keyId, string protectedValue) => _store.Read(NameOf(keyId), protectedValue);

    public static void Delete(Guid keyId)
    {
        if (!_store.Delete(NameOf(keyId)))
        {
            Log.Warning("A key of a connection that is gone could not be removed from the Keychain");
        }
    }

    /// <summary>Tests and the snapshots keep the keys in memory (<see cref="MatTokenStore.InMemory"/>); null = the store of the system again.</summary>
    internal static void UseStoreForTests(MatTokenStore? store) => _store = store ?? new MatTokenStore(Service);

    private static string NameOf(Guid keyId) => keyId.ToString("D");
}
