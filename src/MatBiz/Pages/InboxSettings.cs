using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatDesktop;

namespace MatBiz.Pages;

/// <summary>
/// The tab "Eingangsordner" of the settings: the folder whose PDF and XML files go to the open company as invoices of suppliers, whether it is watched, when it was looked through the last time and what
/// is still in it. Another company has another folder.
/// </summary>
internal sealed class InboxSettings : UserControl
{
    private const int MostShown = 5;

    private readonly MatInfoBar _message = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly MatInfoBar _lock = new() { Margin = new Thickness(0, 0, 0, 10) };
    private readonly MatSettingRow _folderRow;
    private readonly MatSettingRow _onRow;
    private readonly MatSettingRow _runRow;
    private readonly StackPanel _left = new() { Spacing = 6, Margin = new Thickness(0, 12, 0, 0) };
    private bool _isFilling;
    private bool _isBusy;
    private int _wish; // the newest choice of the person
    private (bool IsOn, (Guid? Connection, Guid? Company) Place)? _wished; // the switch stays where they put it while the files are counted

    /// <param name="openAutostart">Leads to "Bei der Anmeldung starten".</param>
    public InboxSettings(Action openAutostart)
    {
        ArgumentNullException.ThrowIfNull(openAutostart);
        ChooseFolder = AskForFolderAsync;
        ChooseButton.Click += async (_, _) =>
        {
            var place = Place; // the window for choosing one can stay open for long
            if (await ChooseFolder() is { } path)
            {
                await SetAsync(path, InboxFolderService.Folder?.IsOn ?? true, place);
            }
        };
        Switch.IsCheckedChanged += async (_, _) =>
        {
            if (!_isFilling)
            {
                await SetAsync(InboxFolderService.Folder?.Path ?? "", Switch.IsChecked == true, Place);
            }
        };
        LookButton.Click += async (_, _) => await LookAsync();
        AutostartButton.Click += (_, _) => openAutostart();
        _folderRow = MatFormFields.Row(T("Ordner", "Folder"), null, ChooseButton);
        _onRow = MatFormFields.SwitchRow(T("Ordner überwachen", "Watch the folder"), T("PDF- und XML-Dateien werden Rechnungsentwürfe im Einkauf.", "PDF and XML files become draft invoices in purchasing."), Switch);
        _runRow = MatFormFields.Row(T("Zuletzt durchgesehen", "Last looked through"), null, LookButton);
        Content = new StackPanel
        {
            Children =
            {
                _lock, _message, _folderRow, _onRow, _runRow,
                MatFormFields.Row(T("Nur solange MatBiz läuft", "Only while MatBiz runs"), T("Starte MatBiz am besten bei der Anmeldung.", "It is best to start MatBiz at sign-in."), AutostartButton, isLast: true),
                _left,
            },
        };
        Ui.WhileShown(this, Subscribe, Unsubscribe, Fill);
        Fill();
    }

    /// <summary>Asks for a folder; the tests put their own answer in its place.</summary>
    internal Func<Task<string?>> ChooseFolder { get; set; }

    internal Button ChooseButton { get; } = Ui.Button("folder-open", T("Ordner wählen", "Choose folder"));

    /// <summary>Counts what a folder holds, which takes a while on a share that sleeps; the tests put their own in its place.</summary>
    internal Func<string, int> Count { get; set; } = InboxFolderService.CountIn;

    internal ToggleSwitch Switch { get; } = new();

    internal Button LookButton { get; } = Ui.Button("refresh", T("Jetzt durchsehen", "Look now"));

    internal Button AutostartButton { get; } = Ui.Button("settings", T("Zur Einstellung", "To the setting"));

    internal string? FolderText => _folderRow.Description;

    internal string? RunText => _runRow.Description;

    internal string? LockText => _lock.HasMessage ? _lock.Text : null;

    internal string? Message => _message.HasMessage ? _message.Text : null;

    /// <summary>The files that are still there, with the reason.</summary>
    internal IReadOnlyList<string> LeftText => [.. _left.Children.OfType<TextBlock>().Select(line => line.Text ?? "")];

    private void Subscribe()
    {
        InboxFolderService.StatusChanged += OnChanged;
        Session.Changed += OnChanged;
        SettingsService.Changed += OnSettings;
    }

    private void Unsubscribe()
    {
        InboxFolderService.StatusChanged -= OnChanged;
        Session.Changed -= OnChanged;
        SettingsService.Changed -= OnSettings;
    }

    private void OnChanged(object? sender, EventArgs e) => Ui.Post(Fill);

    private void OnSettings(object? sender, AppSettings settings) => Ui.Post(Fill);

    private void Fill()
    {
        _isFilling = true;
        try
        {
            var (status, folder) = (InboxFolderService.Status, InboxFolderService.Folder);
            var isAllowed = InboxFolderService.IsAllowed;
            if (isAllowed)
            {
                _lock.Hide();
            }
            else
            {
                _lock.Show(WriteAccess.NoRight, MatInfoSeverity.Info);
            }

            _folderRow.Description = folder is { Path.Length: > 0 } ? folder.Path : F("Noch keiner für {0}.", "None yet for {0}.", Session.Company?.Name ?? "");
            Switch.IsChecked = _wished is { } wished && wished.Place == Place ? wished.IsOn : folder?.IsOn == true;
            ChooseButton.IsEnabled = isAllowed; // also while a pass runs: another choice ends it
            Switch.IsEnabled = isAllowed && folder is { Path.Length: > 0 };
            LookButton.IsEnabled = !_isBusy && status.State is InboxState.Watching or InboxState.FolderMissing;
            _runRow.Description = status.State switch
            {
                InboxState.FolderMissing => T("Der Ordner ist gerade nicht da.", "The folder is not there right now."),
                InboxState.Offline => T("Ohne Server bleiben die Dateien liegen.", "Without the server the files stay."),
                _ => status.LastRun is { } time ? Formats.When(time) : T("Noch nie", "Never"),
            };
            _left.Children.Clear();
            foreach (var file in (status.Left ?? []).Take(MostShown))
            {
                _left.Children.Add(new TextBlock { Text = $"{file.Name}: {file.Reason}", TextWrapping = TextWrapping.Wrap }.Themed("MatText.Muted"));
            }

            if (status.Left?.Count > MostShown)
            {
                _left.Children.Add(new TextBlock { Text = F("und {0} weitere", "and {0} more", status.Left.Count - MostShown) }.Themed("MatText.Muted"));
            }
        }
        finally
        {
            _isFilling = false;
        }
    }

    private static (Guid? Connection, Guid? Company) Place => (Session.ConnectionId, Session.Company?.Id);

    private async Task<string?> AskForFolderAsync() => TopLevel.GetTopLevel(this) is { } window
        && await window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("Eingangsordner wählen", "Choose the incoming folder") }) is [var chosen, ..] ? chosen.TryGetLocalPath() : null;

    /// <summary>
    /// A folder that has files already asks first: they would all go up at once. Counting and asking take their time: what the person chose meanwhile holds, and nothing is written for a company
    /// that was opened since.
    /// </summary>
    private async Task SetAsync(string path, bool isOn, (Guid? Connection, Guid? Company) place)
    {
        _message.Hide();
        var wish = ++_wish;
        _wished = (isOn, place);
        bool IsWanted() => wish == _wish && place == Place;
        try
        {
            var count = isOn ? await Task.Run(() => Count(path)) : 0;
            if (!IsWanted())
            {
                return;
            }

            if (count > 0 && !await ConfirmDialog.AskAsync(Ui.WindowOf(this), count == 1 ? T("1 Datei hochladen?", "Upload 1 file?") : F("{0} Dateien hochladen?", "Upload {0} files?", count),
                    F("Sie liegen schon in diesem Ordner und gehen an {0}.", "They are in this folder already and go to {0}.", Session.Company?.Name ?? ""), T("Hochladen", "Upload"), icon: "upload"))
            {
                return;
            }

            if (IsWanted())
            {
                InboxFolderService.Set(path, isOn);
            }
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, MatInfoSeverity.Error);
        }
        finally
        {
            _wished = wish == _wish ? null : _wished;
            Fill();
        }
    }

    private async Task LookAsync()
    {
        _isBusy = true;
        Fill();
        try
        {
            var report = await InboxFolderService.LookAgainAsync();
            _message.Show(report.IsEmpty ? T("Nichts Neues.", "Nothing new.") : report.Text, report.Refused.Count > 0 ? MatInfoSeverity.Warning : MatInfoSeverity.Success);
        }
        finally
        {
            _isBusy = false;
            Fill();
        }
    }
}
