namespace MatBiz.Core.Infrastructure;

/// <summary>
/// What the answers of Security.framework (OSStatus) mean for a stored secret. Apart from the calls themselves (<see cref="MacKeychain"/>), so every system tests it.
/// An answer that is neither yes nor "there is none" (a locked Keychain, a person who refuses) is an <see cref="InvalidOperationException"/> with its number.
/// </summary>
internal static class KeychainAnswer
{
    public const int Success = 0;
    public const int DuplicateItem = -25299;
    public const int ItemNotFound = -25300;

    /// <summary>Adds the item, or changes the one that is there.</summary>
    public static void Save(Func<int> add, Func<int> update)
    {
        var status = add();
        if (status == DuplicateItem)
        {
            status = update();
        }

        if (status != Success)
        {
            throw Refused("store", status);
        }
    }

    /// <summary>Whether the search found the item.</summary>
    public static bool WasFound(int status) => status switch
    {
        Success => true,
        ItemNotFound => false,
        _ => throw Refused("read", status),
    };

    /// <summary>Whether there was an item to remove.</summary>
    public static bool WasRemoved(int status) => status switch
    {
        Success => true,
        ItemNotFound => false,
        _ => throw Refused("remove", status),
    };

    private static InvalidOperationException Refused(string action, int status) => new($"The Keychain did not {action} the secret ({status})");
}
