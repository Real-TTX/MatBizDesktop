using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Platform;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// The tab "Drucken" of the settings: for each kind of document its printer, the tray, how many and whether it is printed when it is issued, and the printer of the labels. Everything applies at once.
/// </summary>
internal sealed class PrintingSettings : UserControl
{
    private const double ControlWidth = 390; // the same in every row, so the printers stand one below the other

    private readonly MatInfoBar _message = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly ComboBox _labelFormat = Choice(T("Format der Etiketten", "Format of the labels"), 150);
    private readonly Dictionary<string, IReadOnlyList<PaperSource>> _sources = new(StringComparer.Ordinal);
    private IReadOnlyList<string>? _printers;
    private bool _isFilling;

    public PrintingSettings()
    {
        var rows = new StackPanel { Children = { _message } };
        Rows = [.. PrintSettings.Types.Where(type => DocumentKinds.Find(type) is not null).Select(type => new KindRow(this, type))];
        foreach (var row in Rows)
        {
            rows.Children.Add(row.View);
        }

        LabelPrinter = Choice(T("Etikettendrucker", "Label printer"), 230);
        LabelPrinter.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Labels = settings.Labels with { Printer = ChoiceBox.KeyOf(LabelPrinter) } }));
        _labelFormat.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Labels = settings.Labels with { Format = ChoiceBox.KeyOf(_labelFormat) } }));
        rows.Children.Add(MatFormFields.Row(T("Etiketten", "Labels"), null, new StackPanel { Width = ControlWidth, Orientation = Orientation.Horizontal, Spacing = 10, Children = { LabelPrinter, _labelFormat } }, isLast: true));
        Content = rows;
        Ui.WhileShown(this, () => SettingsService.Changed += OnChanged, () => SettingsService.Changed -= OnChanged, AskPrinters);
        Fill();
    }

    /// <summary>The kinds of documents, in their order.</summary>
    internal IReadOnlyList<KindRow> Rows { get; }

    internal ComboBox LabelPrinter { get; }

    internal ComboBox LabelFormatChoice => _labelFormat;

    internal string? Message => _message.HasMessage ? _message.Text : null;

    /// <summary>The printers are not here yet (the pictures and the tests wait for them).</summary>
    internal bool IsLoading { get; private set; }

    private static ComboBox Choice(string name, double width)
    {
        var box = new ComboBox { Width = width };
        AutomationProperties.SetName(box, name);
        ToolTip.SetTip(box, name);
        return box;
    }

    private void OnChanged(object? sender, AppSettings settings) => Ui.Post(Fill);

    /// <summary>The system is asked beside the window: a printer in the network that is away takes its time.</summary>
    private async void AskPrinters()
    {
        IsLoading = true;
        try
        {
            _printers = await Task.Run(Printing.Names);
            Fill();
            foreach (var printer in Rows.Select(row => PrintSettings.Of(row.Type).Printer).OfType<string>().Distinct().ToList())
            {
                await AskSourcesAsync(printer);
            }
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task AskSourcesAsync(string printer)
    {
        _sources[printer] = await Task.Run(() => Printing.SourcesOf(printer));
        Fill();
    }

    private void Fill()
    {
        _isFilling = true;
        try
        {
            foreach (var row in Rows)
            {
                row.Fill();
            }

            var labels = SettingsService.Get().Labels;
            ChoiceBox.Set(LabelPrinter, Entries, labels.Printer, T("Kein Drucker", "No printer"));
            ChoiceBox.Set(_labelFormat, LabelFormats.All.Select(format => new ChoiceEntry(format.Key, format.Title)), LabelFormats.Of(labels.Format).Key);
        }
        finally
        {
            _isFilling = false;
        }
    }

    private IEnumerable<ChoiceEntry> Entries => (_printers ?? []).Select(name => new ChoiceEntry(name, name));

    private void Apply(Action change)
    {
        if (_isFilling)
        {
            return;
        }

        try
        {
            _message.Hide();
            change();
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, MatInfoSeverity.Error);
            Fill();
        }
    }

    /// <summary>One kind of document.</summary>
    internal sealed class KindRow
    {
        private readonly PrintingSettings _owner;
        private readonly StackPanel _further;

        public KindRow(PrintingSettings owner, string type)
        {
            (_owner, Type) = (owner, type);
            var name = DocumentKinds.Of(type).Name();
            Printer = Choice(F("Drucker für {0}", "Printer for {0}", name), 230);
            Source = Choice(F("Papierfach für {0}", "Paper source for {0}", name), 150);
            Copies = new TextBox { Width = 52, TextAlignment = Avalonia.Media.TextAlignment.Right };
            AutomationProperties.SetName(Copies, F("Exemplare für {0}", "Copies of {0}", name));
            WhenIssued = new CheckBox { Content = T("Beim Ausstellen drucken", "Print when issued") };
            Printer.SelectionChanged += (_, _) => owner.Apply(() =>
            {
                var printer = ChoiceBox.KeyOf(Printer);
                PrintSettings.Set(type, known => known with { Printer = printer, Source = null }); // the trays of another printer have other names
                if (printer is not null && !owner._sources.ContainsKey(printer))
                {
                    _ = owner.AskSourcesAsync(printer);
                }
            });
            Source.SelectionChanged += (_, _) => owner.Apply(() => PrintSettings.Set(type, known => known with { Source = ChoiceBox.KeyOf(Source) }));
            WhenIssued.IsCheckedChanged += (_, _) => owner.Apply(() => PrintSettings.Set(type, known => known with { WhenIssued = WhenIssued.IsChecked == true }));
            Copies.LostFocus += (_, _) => TakeCopies();
            Copies.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    TakeCopies();
                    e.Handled = true;
                }
            };
            _further = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0),
                Children = { Copies, new TextBlock { Text = T("Exemplare", "copies"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-4, 0, 8, 0) }.Themed("MatText.Muted"), WhenIssued },
            };
            View = MatFormFields.Row(name, null, new StackPanel { Width = ControlWidth, Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { Printer, Source } }, _further } });
        }

        public string Type { get; }

        public MatSettingRow View { get; }

        internal ComboBox Printer { get; }

        internal ComboBox Source { get; }

        internal TextBox Copies { get; }

        internal CheckBox WhenIssued { get; }

        internal void Fill()
        {
            var known = PrintSettings.Of(Type);
            var canPrint = Printing.CanPrint(Type);
            Printer.IsVisible = canPrint;
            View.Description = canPrint ? null : T("Auf Windows nur über die PDF-Datei.", "On Windows only from the PDF file.");
            ChoiceBox.Set(Printer, _owner.Entries, canPrint ? known.Printer : null, T("Vorher fragen", "Ask first"));
            var sources = known.Printer is { } printer ? _owner._sources.GetValueOrDefault(printer) ?? [] : [];
            ChoiceBox.Set(Source, sources.Select(source => new ChoiceEntry(source.Key, source.Name)), known.Source, T("Standardfach", "Default tray"));
            Source.IsVisible = canPrint && (sources.Count > 1 || known.Source is not null);
            _further.IsVisible = canPrint && known.Printer is not null;
            if (!Copies.IsFocused)
            {
                Copies.Text = Formats.Number(known.Copies);
            }

            WhenIssued.IsChecked = known.WhenIssued;
        }

        private void TakeCopies() => _owner.Apply(() =>
        {
            var copies = Formats.ReadNumber(Copies.Text) is { } number && number == Math.Truncate(number) && Math.Abs(number) < 1000 ? (int)number : 0;
            if (copies != PrintSettings.Of(Type).Copies)
            {
                try
                {
                    PrintSettings.Set(Type, known => known with { Copies = copies });
                }
                catch (BusinessException)
                {
                    Copies.Text = Formats.Number(PrintSettings.Of(Type).Copies); // what holds stands there again, and the sentence says what is possible
                    throw;
                }
            }
        });
    }
}
