using Avalonia.Controls;
using MatBiz.Contracts.Documents;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>The fields of an address of a document. What it does not show (a contact person, a second street line) goes back as it came.</summary>
internal sealed class AddressBox : StackPanel
{
    private DocumentAddressDto? _address;

    /// <param name="fields">The fields of the form.</param>
    /// <param name="prefix">The name of the address at the server (<c>billingAddress</c>).</param>
    /// <param name="tab">The tab it stands on.</param>
    public AddressBox(MatFormFields fields, string prefix, TabItem tab)
    {
        Spacing = 4;
        Children.Add(MatFormFields.Pair(fields.Add(prefix + ".name", "Name", NameBox, tab: tab), fields.Add(prefix + ".nameLine2", T("Zusatz", "Addition"), Addition, tab: tab)));
        Children.Add(fields.Add(prefix + ".street", T("Straße und Hausnummer", "Street and number"), Street, tab: tab));
        Children.Add(MatFormFields.Pair(fields.Add(prefix + ".postalCode", T("PLZ", "Postal code"), PostalCode, tab: tab), fields.Add(prefix + ".city", T("Ort", "City"), City, tab: tab)));
        Children.Add(fields.Add(prefix + ".country", T("Land", "Country"), Country, tab: tab));
    }

    public TextBox NameBox { get; } = new();

    public TextBox Addition { get; } = new();

    public TextBox Street { get; } = new();

    public TextBox PostalCode { get; } = new();

    public TextBox City { get; } = new();

    public ComboBox Country { get; } = ChoiceBox.New();

    /// <summary>What a person can change in it, for the form.</summary>
    public IReadOnlyList<Control> Inputs => [NameBox, Addition, Street, PostalCode, City, Country];

    public void Show(DocumentAddressDto? address)
    {
        _address = address;
        (NameBox.Text, Addition.Text, Street.Text, PostalCode.Text, City.Text) = (address?.Name, address?.NameLine2, address?.Street, address?.PostalCode, address?.City);
        ChoiceBox.Set(Country, Countries.All, address?.Country, "–");
    }

    /// <summary>The address as it stands there; null: none at all.</summary>
    public DocumentAddressDto? Read()
    {
        var read = (_address ?? new DocumentAddressDto()) with
        {
            Name = Words(NameBox), NameLine2 = Words(Addition), Street = Words(Street), PostalCode = Words(PostalCode), City = Words(City), Country = ChoiceBox.KeyOf(Country),
        };
        return read == new DocumentAddressDto() ? null : read;

        static string? Words(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();
    }
}
