using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// Keeps the device keys of MatBiz servers where only this user can read them: Windows DPAPI (the protected value lives in the row of the connection in
/// matbiz.db), macOS Keychain (generic password "info.schmoldt.matbiz.desktop.server", <see cref="MacKeychain"/>). No key ever goes into a log or a command line:
/// every process of the computer may read those.
/// </summary>
internal static class TokenStore
{
    private const string KeychainService = "info.schmoldt.matbiz.desktop.server";
    private static readonly byte[] Entropy = "MatBiz.Server.DeviceToken"u8.ToArray();

    private static readonly Dictionary<string, string> TestTokens = [];
    private static bool _useTestStore;

    /// <summary>Stores the token; returns the value to keep with the connection (Windows) or an empty string (Keychain).</summary>
    public static string Save(string account, string token)
    {
        if (_useTestStore)
        {
            TestTokens[account] = token;
            return "test";
        }

        if (OperatingSystem.IsWindows())
        {
            return Convert.ToBase64String(Protect(token));
        }

        if (OperatingSystem.IsMacOS())
        {
            MacKeychain.Save(KeychainService, account, token);
            return "";
        }

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(token));
    }

    public static string? Read(string account, string protectedValue)
    {
        if (_useTestStore)
        {
            return TestTokens.GetValueOrDefault(account);
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                return protectedValue.Length == 0 ? null : Unprotect(Convert.FromBase64String(protectedValue));
            }

            if (OperatingSystem.IsMacOS())
            {
                var token = MacKeychain.Read(KeychainService, account);
                return string.IsNullOrEmpty(token) ? null : token;
            }

            return protectedValue.Length == 0 ? null : Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or InvalidOperationException or IOException)
        {
            Log.Warning($"The device token could not be read: {exception.GetType().Name}");
            return null;
        }
    }

    public static void Delete(string account)
    {
        if (_useTestStore)
        {
            TestTokens.Remove(account);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            try
            {
                MacKeychain.Delete(KeychainService, account);
            }
            catch (InvalidOperationException exception)
            {
                Log.Warning($"The device token could not be removed: {exception.Message}");
            }
        }
    }

    internal static void UseMemoryForTests(bool enabled)
    {
        _useTestStore = enabled;
        TestTokens.Clear();
    }

    [SupportedOSPlatform("windows")]
    private static byte[] Protect(string token) =>
        ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static string Unprotect(byte[] data) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser));
}
