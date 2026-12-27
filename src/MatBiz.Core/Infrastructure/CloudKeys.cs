using MatDesktop;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// The key this computer has at MatCloud, in the key store of the system, as <see cref="DeviceKeys"/> does it for the servers: on Windows the protected value lies in settings.json, on macOS the
/// key is in the Keychain. It never goes into matbiz.db, a log, a message or a picture. On macOS a call may ask the person for the Keychain: never on the UI thread.
/// </summary>
internal static class CloudKeys
{
    /// <summary>The name of the entries in the Keychain (and part of the protection on Windows): never change it, the key of today would be gone.</summary>
    public const string Service = "info.schmoldt.matbiz.desktop.cloud";

    private static MatTokenStore _store = new(Service);

    /// <summary>Stores a key; returns what settings.json keeps. Throws an <see cref="InvalidOperationException"/> when the system does not take it.</summary>
    public static string Save(Guid keyId, string key) => _store.IsProtected
        ? _store.Save(NameOf(keyId), key)
        : throw new InvalidOperationException("This system has no protected key store.");

    /// <summary>The key, or null when the system has it no more.</summary>
    public static string? Read(Guid keyId, string protectedValue) => _store.Read(NameOf(keyId), protectedValue);

    public static void Delete(Guid keyId)
    {
        if (!_store.Delete(NameOf(keyId)))
        {
            Log.Warning("The key of MatCloud could not be removed from the Keychain");
        }
    }

    /// <summary>Tests and the snapshots keep the key in memory; null = the store of the system again.</summary>
    internal static void UseStoreForTests(MatTokenStore? store) => _store = store ?? new MatTokenStore(Service);

    private static string NameOf(Guid keyId) => keyId.ToString("D");
}
