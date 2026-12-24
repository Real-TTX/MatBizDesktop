namespace MatBiz.Core.Business;

/// <summary>
/// The words of the trade: a hotel calls its "Kunden" "Gäste". The server's menu has them in its titles, so a page that names what an entry of the menu names asks here instead of writing the word
/// itself.
/// </summary>
public static class Terms
{
    /// <summary>The title of an entry of the menu (<c>contacts.Menu.Customers</c>) in the open company; without a menu of the server the word this client has for it.</summary>
    public static string Of(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return NavModel.Build(Session.Me, ShellService.LastMenu()).Find(key)?.Label ?? ClientModules.LabelOf(key) ?? key;
    }
}
