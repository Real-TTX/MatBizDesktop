using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace MatBiz.Core.Infrastructure;

/// <summary>
/// The Keychain of macOS through Security.framework (generic passwords), the same way as in the owner's other desktop apps: the secret stays in this process.
/// Never through /usr/bin/security: its arguments, the secret among them, stand in the process list for everybody on the computer, and an item it created may be read by
/// every program through it. The item trusts MatBiz itself; what the answers mean is in <see cref="KeychainAnswer"/>.
/// </summary>
[SupportedOSPlatform("macos")]
internal static class MacKeychain
{
    private const string SecurityFramework = "/System/Library/Frameworks/Security.framework/Security";
    private const string CoreFoundationFramework = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint Utf8Encoding = 0x08000100; // kCFStringEncodingUTF8

    private static readonly Lazy<Constants> Names = new(Constants.Load);

    /// <summary>Stores the secret (adds or replaces it).</summary>
    public static void Save(string service, string account, string secret)
    {
        using var scope = new Scope();
        var names = Names.Value;
        var bytes = Encoding.UTF8.GetBytes(secret);
        var data = scope.Add(CFDataCreate(IntPtr.Zero, bytes, bytes.Length));
        KeychainAnswer.Save(
            add: () => SecItemAdd(scope.Dictionary([.. Item(scope, service, account), (names.Label, scope.String(service)), (names.ValueData, data)]), IntPtr.Zero),
            update: () => SecItemUpdate(scope.Dictionary(Item(scope, service, account)), scope.Dictionary((names.ValueData, data))));
    }

    /// <summary>The secret, null when there is none. macOS may ask the person first and waits for the answer: not on the UI thread.</summary>
    public static string? Read(string service, string account)
    {
        using var scope = new Scope();
        var names = Names.Value;
        var status = SecItemCopyMatching(
            scope.Dictionary([.. Item(scope, service, account), (names.ReturnData, names.True), (names.MatchLimit, names.MatchLimitOne)]), out var result);
        if (!KeychainAnswer.WasFound(status))
        {
            return null;
        }

        scope.Add(result);
        var bytes = new byte[checked((int)CFDataGetLength(result))];
        if (bytes.Length > 0)
        {
            Marshal.Copy(CFDataGetBytePtr(result), bytes, 0, bytes.Length);
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>Removes the secret; true when there was one.</summary>
    public static bool Delete(string service, string account)
    {
        using var scope = new Scope();
        return KeychainAnswer.WasRemoved(SecItemDelete(scope.Dictionary(Item(scope, service, account))));
    }

    /// <summary>What names one item: a generic password of this service and account.</summary>
    private static (IntPtr Key, IntPtr Value)[] Item(Scope scope, string service, string account) =>
    [
        (Names.Value.Class, Names.Value.ClassGenericPassword),
        (Names.Value.Service, scope.String(service)),
        (Names.Value.Account, scope.String(account)),
    ];

    /// <summary>The CoreFoundation objects of one call, released at its end.</summary>
    private sealed class Scope : IDisposable
    {
        private readonly List<IntPtr> _objects = [];

        public IntPtr Add(IntPtr value)
        {
            if (value == IntPtr.Zero)
            {
                throw new InvalidOperationException("Keychain: CoreFoundation returned nothing");
            }

            _objects.Add(value);
            return value;
        }

        public IntPtr String(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            return Add(CFStringCreateWithBytes(IntPtr.Zero, bytes, bytes.Length, Utf8Encoding, 0));
        }

        public IntPtr Dictionary(params (IntPtr Key, IntPtr Value)[] entries) =>
            Add(CFDictionaryCreate(IntPtr.Zero, entries.Select(entry => entry.Key).ToArray(), entries.Select(entry => entry.Value).ToArray(),
                entries.Length, Names.Value.KeyCallBacks, Names.Value.ValueCallBacks));

        public void Dispose()
        {
            for (var index = _objects.Count - 1; index >= 0; index--)
            {
                CFRelease(_objects[index]);
            }

            _objects.Clear();
        }
    }

    /// <summary>The constants of the frameworks (CFStringRef globals, kCFBooleanTrue, the callbacks of a dictionary).</summary>
    private sealed record Constants(
        IntPtr Class,
        IntPtr ClassGenericPassword,
        IntPtr Service,
        IntPtr Account,
        IntPtr Label,
        IntPtr ValueData,
        IntPtr ReturnData,
        IntPtr MatchLimit,
        IntPtr MatchLimitOne,
        IntPtr True,
        IntPtr KeyCallBacks,
        IntPtr ValueCallBacks)
    {
        public static Constants Load()
        {
            var security = NativeLibrary.Load(SecurityFramework);
            var coreFoundation = NativeLibrary.Load(CoreFoundationFramework);
            IntPtr Value(IntPtr library, string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));
            return new Constants(
                Value(security, "kSecClass"),
                Value(security, "kSecClassGenericPassword"),
                Value(security, "kSecAttrService"),
                Value(security, "kSecAttrAccount"),
                Value(security, "kSecAttrLabel"),
                Value(security, "kSecValueData"),
                Value(security, "kSecReturnData"),
                Value(security, "kSecMatchLimit"),
                Value(security, "kSecMatchLimitOne"),
                Value(coreFoundation, "kCFBooleanTrue"),
                NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryKeyCallBacks"),
                NativeLibrary.GetExport(coreFoundation, "kCFTypeDictionaryValueCallBacks"));
        }
    }

    [DllImport(SecurityFramework)]
    private static extern int SecItemAdd(IntPtr attributes, IntPtr result);

    [DllImport(SecurityFramework)]
    private static extern int SecItemUpdate(IntPtr query, IntPtr attributesToUpdate);

    [DllImport(SecurityFramework)]
    private static extern int SecItemCopyMatching(IntPtr query, out IntPtr result);

    [DllImport(SecurityFramework)]
    private static extern int SecItemDelete(IntPtr query);

    [DllImport(CoreFoundationFramework)]
    private static extern IntPtr CFDictionaryCreate(IntPtr allocator, IntPtr[] keys, IntPtr[] values, nint count, IntPtr keyCallBacks, IntPtr valueCallBacks);

    [DllImport(CoreFoundationFramework)]
    private static extern IntPtr CFStringCreateWithBytes(IntPtr allocator, byte[] bytes, nint length, uint encoding, byte isExternalRepresentation);

    [DllImport(CoreFoundationFramework)]
    private static extern IntPtr CFDataCreate(IntPtr allocator, byte[] bytes, nint length);

    [DllImport(CoreFoundationFramework)]
    private static extern nint CFDataGetLength(IntPtr data);

    [DllImport(CoreFoundationFramework)]
    private static extern IntPtr CFDataGetBytePtr(IntPtr data);

    [DllImport(CoreFoundationFramework)]
    private static extern void CFRelease(IntPtr value);
}
