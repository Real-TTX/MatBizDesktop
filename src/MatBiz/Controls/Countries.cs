namespace MatBiz.Controls;

/// <summary>
/// The countries an address can have: the three this program is made for first, then the EU and the neighbours by name. One that is stored and not among them stays (<see cref="ChoiceBox.Set"/>).
/// The names stand here, because the ones of the system come in the language of the system.
/// </summary>
internal static class Countries
{
    public static IEnumerable<ChoiceEntry> All =>
    [
        new("DE", T("Deutschland", "Germany")),
        new("AT", T("Österreich", "Austria")),
        new("CH", T("Schweiz", "Switzerland")),
        .. Others.OrderBy(entry => entry.Label, StringComparer.CurrentCulture),
    ];

    private static IEnumerable<ChoiceEntry> Others =>
    [
        new("BE", T("Belgien", "Belgium")),
        new("BG", T("Bulgarien", "Bulgaria")),
        new("CY", T("Zypern", "Cyprus")),
        new("CZ", T("Tschechien", "Czechia")),
        new("DK", T("Dänemark", "Denmark")),
        new("EE", T("Estland", "Estonia")),
        new("ES", T("Spanien", "Spain")),
        new("FI", T("Finnland", "Finland")),
        new("FR", T("Frankreich", "France")),
        new("GB", T("Vereinigtes Königreich", "United Kingdom")),
        new("GR", T("Griechenland", "Greece")),
        new("HR", T("Kroatien", "Croatia")),
        new("HU", T("Ungarn", "Hungary")),
        new("IE", T("Irland", "Ireland")),
        new("IS", T("Island", "Iceland")),
        new("IT", T("Italien", "Italy")),
        new("LI", "Liechtenstein"),
        new("LT", T("Litauen", "Lithuania")),
        new("LU", T("Luxemburg", "Luxembourg")),
        new("LV", T("Lettland", "Latvia")),
        new("MT", "Malta"),
        new("NL", T("Niederlande", "Netherlands")),
        new("NO", T("Norwegen", "Norway")),
        new("PL", T("Polen", "Poland")),
        new("PT", "Portugal"),
        new("RO", T("Rumänien", "Romania")),
        new("SE", T("Schweden", "Sweden")),
        new("SI", T("Slowenien", "Slovenia")),
        new("SK", T("Slowakei", "Slovakia")),
        new("TR", T("Türkei", "Türkiye")),
        new("UA", "Ukraine"),
        new("US", T("Vereinigte Staaten", "United States")),
    ];
}
