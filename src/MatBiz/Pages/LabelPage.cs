using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MatBiz.Contracts.Items;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Platform;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// "Etiketten": which items, how many of each and on which format, with the label as it comes out beside it. The number belongs to the chosen row and stands beside the table, never in it. A scan adds
/// one label. Nothing of it is saved anywhere but the printer and the format.
/// </summary>
internal sealed class LabelPage : UserControl, ITakesFocus, IScanTarget
{
    private readonly List<LabelOrder> _orders = [];
    private readonly RecordPicker _picker;
    private readonly TextBox _count = new();
    private readonly ComboBox _format = ChoiceBox.New();
    private readonly ComboBox _printer = ChoiceBox.New();
    private readonly LabelView _label = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly MatInfoBar _problem = new();
    private readonly MatFormFields _fields = new();
    private bool _isFilling;
    private bool _isBusy;
    private bool _isTyping; // the label changes, and what stands in the box of the number is the person's
    private volatile bool _isQueued;

    /// <param name="item">The item it begins with; null: none yet.</param>
    public LabelPage(ItemDto? item)
    {
        _picker = new RecordPicker(search => ItemService.List().Where(known => ItemService.Matches(known, search)).Select(known => new PickEntry(known.Id, known.Name, known.Number)), T("Artikel hinzufügen", "Add an item")) { Width = 320 };
        AutomationProperties.SetName(_picker, T("Artikel hinzufügen", "Add an item"));
        _picker.ChosenChanged += (_, _) =>
        {
            if (_picker.ChosenId is { } id && ItemService.Find(id) is { } picked)
            {
                Add(picked);
                Ui.Post(() => _picker.Set(null, null)); // the box is in the middle of its own change
            }
        };
        Table = new MatTable<LabelOrder>(T("Etiketten", "Labels")) { EmptyText = T("Noch kein Artikel", "No item yet") };
        Table.AddColumn(T("Artikel", "Item"), "*", order => MatTable.TwoLineCell(order.Item.Name, order.Item.Number))
            .AddColumn(T("Etiketten", "Labels"), "90", order => MatTable.NumberCell(Formats.Quantity(order.Count), isStrong: true), alignRight: true);
        Table.SelectionChanged += (_, _) => ShowChosen();

        _isFilling = true;
        ChoiceBox.Set(_format, LabelService.Formats.Select(format => new ChoiceEntry(format.Key, format.Title)), LabelFormats.Of(SettingsService.Get().Labels.Format).Key);
        _isFilling = false;
        _format.SelectionChanged += (_, _) => Remember();
        _printer.SelectionChanged += (_, _) => Remember();
        _count.TextChanged += (_, _) => TakeCount();

        Page = new MatPage(T("Etiketten", "Labels"));
        Page.SetToolbar(new WrapPanel { Children = { _picker } });
        var preview = new Border { Child = _label, Padding = new Thickness(14), HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 120 }.Use(Border.BackgroundProperty, "Mat.Surface2");
        preview.CornerRadius = new CornerRadius(MatTokens.Size.Radius);
        AutomationProperties.SetName(_label, T("Vorschau des Etiketts", "Preview of the label"));
        var side = new ScrollViewer
        {
            Width = 306,
            Margin = new Thickness(24, 0, 0, 0),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Spacing = 4,
                Margin = new Thickness(0, 0, 16, 0), // room for the scroll bar, as beside every form
                Children =
                {
                    preview, _problem, _fields.Add("count", T("Anzahl", "Number"), _count), _fields.Add("format", "Format", _format), _fields.Add("printer", T("Etikettendrucker", "Label printer"), _printer),
                },
            },
        };
        _problem.Margin = new Thickness(0, 8, 0, 0);
        Page.Body = new DockPanel { Children = { Ui.Docked(side, Dock.Right), Table } };
        PrintButton.Click += async (_, _) => await PrintAsync();
        RemoveButton.Click += (_, _) =>
        {
            if (Table.SelectedItem is { } order)
            {
                _orders.RemoveAll(known => known.Item.Id == order.Item.Id);
                Show(null);
            }
        };
        BackButton.Click += (_, _) => Ui.MainOf(this)?.GoBack();
        MatActionBar.SetSeparated(RemoveButton, true);
        Page.SetFooter(new MatActionBar { Children = { PrintButton, BackButton, RemoveButton } });
        Content = Page;
        if (item is not null)
        {
            _orders.Add(new LabelOrder(item, 1));
        }

        Show(item?.Id);
        Ui.WhileShown(this, () => Cache.Changed += OnRecords, () => Cache.Changed -= OnRecords, () =>
        {
            Renew();
            FillPrinters();
        });
    }

    internal MatPage Page { get; }

    internal MatTable<LabelOrder> Table { get; }

    internal IReadOnlyList<LabelOrder> Orders => _orders;

    internal RecordPicker ItemPicker => _picker;

    internal TextBox CountBox => _count;

    internal ComboBox FormatChoice => _format;

    internal ComboBox PrinterChoice => _printer;

    internal LabelView Label => _label;

    internal string? Problem => _problem.HasMessage ? _problem.Text : null;

    internal Button PrintButton { get; } = Ui.Button("print", T("Drucken", "Print"), "MatButton.Primary");

    internal Button RemoveButton { get; } = Ui.Button("trash", T("Herausnehmen", "Remove"));

    internal Button BackButton { get; } = Ui.Button("back", T("Zurück", "Back"));

    private LabelFormat Format => LabelFormats.Of(ChoiceBox.KeyOf(_format));

    public void TakeFocus(NavigationMethod method)
    {
        if (_orders.Count > 0)
        {
            _count.Focus(method);
            _count.SelectAll();
        }
        else
        {
            _picker.Focus(method);
        }
    }

    public void TakeScan(string code)
    {
        try
        {
            if (ItemService.FindByCode(code) is { } item)
            {
                ItemService.DemandActive(item);
                Page.Message.Hide();
                Add(item);
            }
            else
            {
                Page.Message.Show(Scans.Unknown(code), MatInfoSeverity.Warning);
            }
        }
        catch (BusinessException exception)
        {
            Page.Message.Show(exception.Message, MatInfoSeverity.Warning);
        }
    }

    private void OnRecords(object? sender, CacheChangedEventArgs e)
    {
        if (!_isQueued)
        {
            _isQueued = true;
            Ui.Post(() =>
            {
                _isQueued = false;
                Renew();
            });
        }
    }

    /// <summary>The names and prices of now: a label goes onto the goods, and the page may have been open since yesterday.</summary>
    private void Renew()
    {
        var isOther = false;
        for (var at = 0; at < _orders.Count; at++)
        {
            if (ItemService.Find(_orders[at].Item.Id) is { } now && !ReferenceEquals(now, _orders[at].Item))
            {
                _orders[at] = _orders[at] with { Item = now };
                isOther = true;
            }
        }

        if (isOther)
        {
            Show(Table.SelectedItem?.Item.Id, isTyping: true);
        }
    }

    /// <summary>One more label of an item.</summary>
    private void Add(ItemDto item)
    {
        TakeCount(); // the box tells of a change a moment later, and by then another row is the chosen one
        Renew();
        _fields.Clear();
        var at = _orders.FindIndex(order => order.Item.Id == item.Id);
        if (at < 0)
        {
            _orders.Add(new LabelOrder(item, 1));
        }
        else
        {
            _orders[at] = _orders[at] with { Count = Math.Min(LabelService.Most, _orders[at].Count + 1) };
        }

        Show(item.Id);
    }

    private void Show(Guid? chosen, bool isTyping = false)
    {
        _isTyping = isTyping; // the table tells of the choice as well
        Table.SetItems([.. _orders], order => order.Item.Id, preferredKey: chosen);
        ShowChosen();
        _isTyping = false;
    }

    private void ShowChosen()
    {
        var order = Table.SelectedItem;
        _isFilling = true;
        try
        {
            if (!_isTyping && Formats.ReadNumber(_count.Text) != order?.Count)
            {
                _count.Text = order is null ? "" : Formats.Number(order.Count);
            }
        }
        finally
        {
            _isFilling = false;
        }

        _count.IsEnabled = RemoveButton.IsEnabled = order is not null;
        PrintButton.IsEnabled = _orders.Count > 0 && !_isBusy;
        _problem.Hide();
        try
        {
            _label.Show(order is null ? null : LabelContent.Of(order.Item), Format);
        }
        catch (BusinessException exception)
        {
            _label.Show(null, Format);
            _problem.Show(exception.Message, MatInfoSeverity.Warning);
        }
    }

    private void TakeCount()
    {
        if (_isFilling || Table.SelectedItem is not { } order)
        {
            return;
        }

        _fields.Clear();
        if (Formats.ReadNumber(_count.Text) == order.Count)
        {
            return;
        }

        if (Formats.ReadNumber(_count.Text) is { } count && count == Math.Truncate(count) && count is >= 1 and <= LabelService.Most)
        {
            _orders[_orders.FindIndex(known => known.Item.Id == order.Item.Id)] = order with { Count = (int)count };
            Show(order.Item.Id);
        }
        else
        {
            _fields.ShowError("count", F("Gib 1 bis {0} Etiketten an.", "Enter 1 to {0} labels.", LabelService.Most));
        }
    }

    private void Remember()
    {
        if (!_isFilling)
        {
            _fields.Clear();
            SettingsService.Update(settings => settings with { Labels = new LabelPrinting { Printer = ChoiceBox.KeyOf(_printer), Format = Format.Key } });
            ShowChosen();
        }
    }

    /// <summary>The printers are asked for beside the window: one in the network takes its time.</summary>
    private async void FillPrinters()
    {
        var names = await Task.Run(Printing.Names);
        _isFilling = true;
        ChoiceBox.Set(_printer, names.Select(name => new ChoiceEntry(name, name)), SettingsService.Get().Labels.Printer, T("Kein Drucker", "No printer"));
        _isFilling = false;
    }

    private async Task PrintAsync()
    {
        if (_isBusy || _orders.Count == 0)
        {
            return;
        }

        _fields.Clear();
        Page.Message.Hide();
        TakeCount(); // the box tells of a change a moment later
        if (Table.SelectedItem is { } order && Formats.ReadNumber(_count.Text) != order.Count)
        {
            return; // what stands in the field is no number of labels, and it says so
        }

        Renew();
        if (_orders.FirstOrDefault(known => ItemService.Find(known.Item.Id) is null) is { } gone)
        {
            Page.Message.Show(F("„{0}“ gibt es nicht mehr, nimm ihn heraus.", "“{0}” is gone, remove it.", gone.Item.Name), MatInfoSeverity.Error);
            return;
        }

        _isBusy = true;
        var labels = _orders.Sum(known => known.Count);
        try
        {
            await PageActions.RunAsync(Page, () => LabelService.PrintAsync([.. _orders], Format), labels == 1 ? T("1 Etikett gesendet.", "1 label sent.") : F("{0} Etiketten gesendet.", "{0} labels sent.", labels), _fields, PrintButton);
        }
        catch (OperationCanceledException)
        {
            // the printer asked for something, and the person closed that window
        }
        finally
        {
            _isBusy = false;
            PrintButton.IsEnabled = _orders.Count > 0;
        }
    }
}
