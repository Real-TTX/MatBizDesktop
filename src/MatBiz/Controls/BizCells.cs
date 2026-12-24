using Avalonia.Controls;
using Avalonia.Media;
using MatBiz.Contracts.Contacts;
using MatBiz.Contracts.Items;
using MatBiz.Core.Business;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>The cells of the tables of the modules: amounts, quantities, dates and the pills of a state. The words of a state stand here once, for the lists and the forms.</summary>
internal static class BizCells
{
    /// <summary>An amount in the currency of the open company; "–" for none.</summary>
    public static TextBlock Money(decimal? amount, bool isStrong = false) => MatTable.NumberCell(MoneyText(amount), isStrong);

    public static string MoneyText(decimal? amount) => amount is { } value ? Formats.Money(value, Session.Company?.Currency) : "–";

    public static TextBlock Quantity(decimal value) => MatTable.NumberCell(Formats.Quantity(value));

    public static TextBlock Date(DateOnly? value) => MatTable.TextCell(Formats.Date(value), "Mat.TextMuted");

    /// <summary>A text that takes as many lines as it needs, for what somebody wrote.</summary>
    public static TextBlock Long(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Avalonia.Thickness(0, 4) };

    /// <summary>A check, or nothing.</summary>
    public static Control Check(bool isOn, string name)
    {
        var icon = new MatIcon { Icon = "check", Size = 16, IsVisible = isOn, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left }.Use(MatIcon.ForegroundProperty, "Mat.AccentText");
        Avalonia.Automation.AutomationProperties.SetName(icon, name);
        return icon;
    }

    /// <summary>A pill keeps its own width at the left of its column.</summary>
    public static MatStatePill InCell(MatStatePill pill)
    {
        (pill.HorizontalAlignment, pill.VerticalAlignment) = (Avalonia.Layout.HorizontalAlignment.Left, Avalonia.Layout.VerticalAlignment.Center);
        return pill;
    }

    /// <summary>What a contact is to the company; a state that matters more takes the place.</summary>
    public static MatStatePill Pill(ContactDto contact) => contact switch
    {
        { Status: ContactStatus.Locked } => new MatStatePill(StateOf(ContactStatus.Locked), "lock", MatTone.Warning),
        { Status: ContactStatus.Inactive } => new MatStatePill(StateOf(ContactStatus.Inactive), "minus", MatTone.Muted),
        { Status: ContactStatus.Lead } => new MatStatePill(StateOf(ContactStatus.Lead), "star", MatTone.Info),
        { IsCustomer: true, IsSupplier: true } => new MatStatePill(T("Kunde und Lieferant", "Customer and supplier"), "users", MatTone.Accent),
        { IsCustomer: true } => new MatStatePill(T("Kunde", "Customer"), "user", MatTone.Accent),
        { IsSupplier: true } => new MatStatePill(T("Lieferant", "Supplier"), "export", MatTone.Muted),
        _ => new MatStatePill(T("Kontakt", "Contact"), "user", MatTone.Muted),
    };

    public static string StateOf(ContactStatus status) => status switch
    {
        ContactStatus.Lead => T("Interessent", "Lead"),
        ContactStatus.Inactive => T("Inaktiv", "Inactive"),
        ContactStatus.Locked => T("Gesperrt", "Locked"),
        _ => T("Aktiv", "Active"),
    };

    public static string NameOf(AddressKind kind) => kind switch
    {
        AddressKind.Billing => T("Rechnungsanschrift", "Billing address"),
        AddressKind.Shipping => T("Lieferanschrift", "Shipping address"),
        _ => T("Weitere Anschrift", "Other address"),
    };

    public static string NameOf(NoteKind kind) => kind switch
    {
        NoteKind.Call => T("Anruf", "Call"),
        NoteKind.Meeting => T("Termin", "Meeting"),
        NoteKind.Mail => T("E-Mail", "E-mail"),
        _ => T("Notiz", "Note"),
    };

    public static string StateOf(ItemStatus status) => status switch
    {
        ItemStatus.Inactive => T("Inaktiv", "Inactive"),
        ItemStatus.Discontinued => T("Auslaufend", "Discontinued"),
        _ => T("Aktiv", "Active"),
    };
}
