using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Media;
using MatBiz.Contracts.Fields;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatDesktop;

namespace MatBiz.Controls;

/// <summary>
/// The fields a company made itself for a kind of record, one input for each: a text, a number, a date, yes or no, values of a list. A field of a type this client does not write (a reference, one
/// of a newer server) is only shown. Everything that was not touched goes back exactly as it came, also the values of fields nobody defines any more.
/// <para>The server names an error <c>cf.&lt;key&gt;</c>, and so are the fields registered in the form.</para>
/// </summary>
internal sealed class CustomFieldsPanel : UserControl
{
    /// <summary>What the server puts before the key in the name of a field.</summary>
    public const string Prefix = "cf.";

    private readonly string _recordType;
    private readonly MatFormFields _fields;
    private readonly TabItem? _tab;
    private readonly StackPanel _rows = new() { Spacing = 4 };
    private readonly List<Editor> _editors = [];
    private JsonElement? _stored;

    /// <param name="recordType">The kind of the record (<c>contacts.contact</c>).</param>
    /// <param name="fields">The fields of the form: an error of the server finds its place.</param>
    /// <param name="tab">The tab the panel stands on; it is hidden while the company has no fields of its own.</param>
    public CustomFieldsPanel(string recordType, MatFormFields fields, TabItem? tab = null)
    {
        (_recordType, _fields, _tab) = (recordType, fields, tab);
        Content = _rows;
        Show(null);
    }

    /// <summary>What stands in the inputs, to compare.</summary>
    public string Signature => string.Join('\u001e', _editors.Select(editor => editor.Shown()));

    /// <summary>Builds the inputs from the definitions of now and fills them. <paramref name="stored"/> is <c>CustomFields</c> of the record; null: it has none.</summary>
    public void Show(JsonElement? stored)
    {
        _stored = stored;
        _editors.Clear();
        _rows.Children.Clear();
        _fields.RemoveWhere(field => MatFormFields.GetField(field)?.StartsWith(Prefix, StringComparison.Ordinal) == true);
        var values = CustomFieldJson.Read(stored);
        var section = "";
        foreach (var field in Lookups.FieldsOf(_recordType).OrderBy(field => string.IsNullOrEmpty(field.Section) ? 0 : 1).ThenBy(field => field.Section, StringComparer.CurrentCulture))
        {
            if ((field.Section ?? "") != section)
            {
                section = field.Section ?? "";
                _rows.Children.Add(MatFormFields.Section(section, isFirst: _rows.Children.Count == 0));
            }

            var editor = EditorOf(field, values);
            _editors.Add(editor);
            _rows.Children.Add(_fields.Add(Prefix + field.Key, field.Required ? field.Label + " *" : field.Label, editor.Control, field.Hint, _tab));
        }

        if (_tab is not null)
        {
            _tab.IsVisible = _editors.Count > 0;
        }
    }

    /// <summary>The values as the server wants them; null when the record has none and nothing was typed.</summary>
    /// <exception cref="BusinessException">Something is no number or no date; the exception names the field.</exception>
    public JsonElement? Read()
    {
        var values = _stored is { ValueKind: JsonValueKind.Object } stored ? JsonObject.Create(stored)! : [];
        foreach (var editor in _editors.Where(editor => editor.Read is not null && editor.Shown() != editor.Before))
        {
            values[editor.Field.Key] = editor.Read!();
        }

        if (values.Count == 0)
        {
            return null;
        }

        using var document = JsonDocument.Parse(values.ToJsonString());
        return document.RootElement.Clone();
    }

    /// <summary>The input of a field (tests).</summary>
    internal Control? InputOf(string key) => _editors.Find(editor => editor.Field.Key == key)?.Control;

    private static Editor EditorOf(CustomFieldDto field, Dictionary<string, string[]> values)
    {
        var stored = values.GetValueOrDefault(field.Key) ?? [];
        var value = stored.FirstOrDefault() ?? "";
        switch (field.Type)
        {
            case CustomFieldType.Text:
            case CustomFieldType.LongText:
                var text = new TextBox { Text = value };
                if (field.Type == CustomFieldType.LongText)
                {
                    (text.AcceptsReturn, text.TextWrapping, text.MinHeight) = (true, TextWrapping.Wrap, 76);
                }

                return new Editor(field, text, () => text.Text ?? "", () => Word(text.Text?.Trim()));

            case CustomFieldType.Number when value.Length == 0 || decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _):
                var number = new TextBox { Text = value.Length == 0 ? "" : Formats.Number(decimal.Parse(value, NumberStyles.Number, CultureInfo.InvariantCulture)) };
                return new Editor(field, number, () => number.Text ?? "", () => string.IsNullOrWhiteSpace(number.Text) ? null
                    : JsonValue.Create(Formats.ReadNumber(number.Text) ?? throw new BusinessException(T("Das ist keine Zahl.", "This is not a number."), Prefix + field.Key)));

            case CustomFieldType.Date when value.Length == 0 || DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _):
                var date = DateInput.New(value.Length == 0 ? null : DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture));
                return new Editor(field, date, () => DateInput.ShownIn(date), () => Word(DateInput.Read(date, Prefix + field.Key)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

            case CustomFieldType.Bool:
                var yes = new CheckBox { IsChecked = value == "true", Content = T("Ja", "Yes") };
                return new Editor(field, yes, () => yes.IsChecked == true ? "1" : "0", () => JsonValue.Create(yes.IsChecked == true));

            case CustomFieldType.Select:
                var choice = ChoiceBox.New();
                ChoiceBox.Set(choice, ValuesOf(field), value, none: "–", labelOfUnknown: Lookups.LabelOf(field.LookupKey ?? "", value));
                return new Editor(field, choice, () => ChoiceBox.KeyOf(choice) ?? "", () => Word(ChoiceBox.KeyOf(choice)));

            case CustomFieldType.MultiSelect:
                List<CheckBox> boxes = [.. ValuesOf(field).Concat(stored.Except(ValuesOf(field).Select(entry => entry.Key)).Select(key => new ChoiceEntry(key, Lookups.LabelOf(field.LookupKey ?? "", key) ?? key)))
                    .Select(entry => new CheckBox { Content = entry.Label, Tag = entry.Key, IsChecked = stored.Contains(entry.Key) })];
                var all = new WrapPanel { ItemSpacing = MatTokens.Size.Space4 };
                all.Children.AddRange(boxes);
                return new Editor(field, all, () => string.Join('\u001d', Chosen()), () => Chosen() is { Count: > 0 } chosen ? new JsonArray([.. chosen.Select(key => JsonValue.Create(key))]) : null);

                List<string> Chosen() => [.. boxes.Where(box => box.IsChecked == true).Select(box => (string)box.Tag!)];

            default:
                var shown = values.GetValueOrDefault(field.Key + CustomFieldJson.LabelSuffix) ?? stored;
                return new Editor(field, new TextBox { Text = shown.Length == 0 ? "–" : string.Join(", ", shown), IsReadOnly = true, IsEnabled = false }, () => "", null);
        }
    }

    private static IReadOnlyList<ChoiceEntry> ValuesOf(CustomFieldDto field) => [.. Lookups.List(field.LookupKey ?? "").Select(value => new ChoiceEntry(value.Key, value.Label))];

    private static JsonNode? Word(string? text) => string.IsNullOrEmpty(text) ? null : JsonValue.Create(text);

    /// <summary>An input. <see cref="Shown"/> is what stands in it, <see cref="Read"/> its value for the server; null: it is only shown.</summary>
    private sealed class Editor(CustomFieldDto field, Control control, Func<string> shown, Func<JsonNode?>? read)
    {
        public CustomFieldDto Field { get; } = field;

        public Control Control { get; } = control;

        public Func<string> Shown { get; } = shown;

        public Func<JsonNode?>? Read { get; } = read;

        public string Before { get; } = shown();
    }
}
