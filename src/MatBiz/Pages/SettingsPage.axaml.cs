using Avalonia.Controls;
using Avalonia.Interactivity;
using MatDesktop;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;

namespace MatBiz.Pages;

/// <summary>
/// The settings of this computer in tabs. Every change goes through the business layer (SettingsService, AutostartService, UpdateService), which checks
/// values and policies; an error is shown at its field or above the tabs.
/// </summary>
public partial class SettingsPage : UserControl
{
    public const string GeneralTab = "general";
    public const string PrintingTab = "printing";
    public const string InboxTab = "inbox";
    public const string UpdatesTab = "updates";
    public const string AdvancedTab = "advanced";

    private bool _isLoading;
    private UpdateManifest? _availableUpdate;
    private string? _updateFailure;
    private bool _isUpdating;
    private bool _isRebuilding;

    public SettingsPage()
    {
        InitializeComponent();
        AutostartSwitch.IsCheckedChanged += (_, _) => Apply(() =>
        {
            if (AutostartSwitch.IsChecked == true)
            {
                AutostartService.Enable(App.ExecutablePath);
            }
            else
            {
                AutostartService.Disable();
            }
        });
        TrayRow.Description = TrayBehavior.Description;
        TraySwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { MinimizeToTray = TraySwitch.IsChecked == true }));
        LanguageRow.LanguageChanged += (_, language) => Apply(() => SettingsService.Update(settings => settings with { Language = language }));
        LanguageRow.RestartRequested += (_, _) => Ui.MainOf(this)?.Main.Restart();
        NoticeSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ShowNotices = NoticeSwitch.IsChecked == true }));
        OfflineDraftsSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { AllowOfflineDrafts = OfflineDraftsSwitch.IsChecked == true }));
        ScanGapChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ScanGapMilliseconds = NumberOf(ScanGapChoice, settings.ScanGapMilliseconds) }));
        ScanLengthChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { ScanShortestCode = NumberOf(ScanLengthChoice, settings.ScanShortestCode) }));
        PrintingTabItem.Content = PrintingRows = new PrintingSettings();
        InboxTabItem.Content = InboxRows = new InboxSettings(() => SelectTab(GeneralTab));
        ThemeChoice.SelectionChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { Theme = (ThemeChoice)Math.Max(0, ThemeChoice.SelectedIndex) }));
        CheckUpdatesSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { CheckForUpdates = CheckUpdatesSwitch.IsChecked == true }));
        AutoInstallSwitch.IsCheckedChanged += (_, _) => Apply(() => SettingsService.Update(settings => settings with { InstallUpdatesAutomatically = AutoInstallSwitch.IsChecked == true }));

        Ui.WhileShown(this, Subscribe, Unsubscribe, Load);
        Load();
    }

    internal PrintingSettings PrintingRows { get; }

    internal InboxSettings InboxRows { get; }

    public void SelectTab(string tab) => Tabs.SelectedItem = tab switch
    {
        PrintingTab => PrintingTabItem,
        InboxTab when InboxTabItem.IsVisible => InboxTabItem,
        UpdatesTab => UpdatesTabItem,
        AdvancedTab => AdvancedTabItem,
        _ => GeneralTabItem,
    };

    private void Subscribe()
    {
        SettingsService.Changed += OnSettingsChanged;
        UpdateCoordinator.Checked += OnUpdateChecked;
        SyncService.StatusChanged += OnSyncStatusChanged;
        Session.Changed += OnSessionChanged;
    }

    private void Unsubscribe()
    {
        SettingsService.Changed -= OnSettingsChanged;
        UpdateCoordinator.Checked -= OnUpdateChecked;
        SyncService.StatusChanged -= OnSyncStatusChanged;
        Session.Changed -= OnSessionChanged;
        _updateFailure = null; // checks go on without this page
    }

    private void OnSettingsChanged(object? sender, AppSettings settings) => Ui.Post(Load);

    private void OnSessionChanged(object? sender, EventArgs e) => Ui.Post(ShowInboxTab);

    /// <summary>Only a company that buys with MatBiz has a folder for the invoices of its suppliers.</summary>
    private void ShowInboxTab()
    {
        InboxTabItem.IsVisible = InboxFolderService.IsOffered;
        if (Tabs.SelectedItem == InboxTabItem && !InboxTabItem.IsVisible)
        {
            Tabs.SelectedItem = GeneralTabItem;
        }
    }

    private static int NumberOf(ComboBox box, int otherwise) => int.TryParse(ChoiceBox.KeyOf(box), out var number) ? number : otherwise;

    private void OnUpdateChecked(object? sender, UpdateCheckResult result) => Ui.Post(() =>
    {
        _updateFailure = null;
        Load();
    });

    /// <summary>Shows the stored settings (again after every change).</summary>
    private void Load()
    {
        _isLoading = true;
        try
        {
            var settings = SettingsService.Get();
            if (AccessPolicy.AreUpdatesDisabled)
            {
                PolicyNote.Show(T("Deine Organisation hat Updates ausgeschaltet.", "Your organization has turned off updates."), InfoSeverity.Info);
            }
            else
            {
                PolicyNote.Hide();
            }

            ThemeChoice.SelectedIndex = (int)settings.Theme;
            LanguageRow.Show(settings.Language);
            AutostartSwitch.IsChecked = AutostartService.IsEnabled();
            AutostartSwitch.IsEnabled = AutostartService.IsSupported;
            TraySwitch.IsChecked = settings.MinimizeToTray;
            NoticeSwitch.IsChecked = settings.ShowNotices;
            OfflineDraftsSwitch.IsChecked = settings.AllowOfflineDrafts;
            ChoiceBox.Set(ScanGapChoice, new[] { 20, 30, 40, 50 }.Append(settings.ScanGapMilliseconds).Distinct().Order().Select(gap => new ChoiceEntry($"{gap}", $"{gap} ms")), $"{settings.ScanGapMilliseconds}");
            ChoiceBox.Set(ScanLengthChoice, new[] { 4, 6, 8, 12 }.Append(settings.ScanShortestCode).Distinct().Order().Select(length => new ChoiceEntry($"{length}", F("{0} Zeichen", "{0} characters", length))), $"{settings.ScanShortestCode}");
            ShowInboxTab();

            InstalledVersionText.Text = MatVersion.Value(AppInfo.Version, AppInfo.Channel);
            ChannelText.Text = AppInfo.Channel switch
            {
                "release" => "Release (Branch main)",
                "nightly" => "Nightly (Branch dev)",
                _ => T("Lokaler Build – keine Updates", "Local build – no updates"),
            };
            CheckUpdatesSwitch.IsChecked = settings.CheckForUpdates;
            AutoInstallSwitch.IsChecked = settings.InstallUpdatesAutomatically;
            CheckUpdatesSwitch.IsEnabled = AutoInstallSwitch.IsEnabled = UpdateService.CanUpdate;
            ShowUpdateButtons();
            LauncherManagedCard.IsVisible = LauncherLink.IsManaged;
            LastCheckText.Text = Formats.When(UpdateService.LastCheck);
            if (UpdateService.LastResult is { } result)
            {
                ShowUpdateResult(result);
            }

            DataFolderRow.Description = AppPaths.DataDirectory;
            ShowCache();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void Apply(Action change)
    {
        if (_isLoading)
        {
            return;
        }

        try
        {
            FormErrors.ShowError(this, null, "");
            PageMessage.Hide();
            change();
        }
        catch (BusinessException exception)
        {
            if (!FormErrors.ShowError(this, exception.Field, exception.Message))
            {
                PageMessage.Show(exception.Message, InfoSeverity.Error);
            }

            Load();
        }
    }

    // ---------------------------------------------------------------------------------------------------------------- Updates

    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e)
    {
        var focus = CheckUpdateButton.FocusWithin();
        SetUpdating(true);
        CheckSpinner.IsVisible = true;
        try
        {
            await UpdateCoordinator.CheckAsync();
        }
        catch (BusinessException exception)
        {
            UpdateMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            SetUpdating(false);
            CheckSpinner.IsVisible = false;
            Ui.GiveFocusBack(CheckUpdateButton, focus);
        }
    }

    /// <summary>
    /// While MatBiz looks for an update or installs one, neither starts again. The page loads again in the middle of it (the build that is tried is stored, a check in the background ends),
    /// so the buttons ask here every time.
    /// </summary>
    private void SetUpdating(bool isUpdating)
    {
        _isUpdating = isUpdating;
        ShowUpdateButtons();
    }

    private void ShowUpdateButtons()
    {
        CheckUpdateButton.IsEnabled = !_isUpdating && UpdateService.CanUpdate;
        InstallUpdateButton.IsEnabled = !_isUpdating;
    }

    private void ShowUpdateResult(UpdateCheckResult result)
    {
        _availableUpdate = result.Manifest;
        // where MatBiz cannot replace itself the way is the button "Versionen auf GitHub"
        InstallUpdateButton.IsVisible = result is { IsUpdateAvailable: true, CanInstall: true };
        // why an installation failed stays until the next try or check: the page loads again after every changed setting
        if (_updateFailure is not null)
        {
            UpdateMessage.Show(_updateFailure, InfoSeverity.Error);
            return;
        }

        UpdateMessage.Show(result.Message, result.IsUpdateAvailable ? InfoSeverity.Success : InfoSeverity.Info);
    }

    private async void OnInstallUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null)
        {
            return;
        }

        var focus = InstallUpdateButton.FocusWithin();
        _updateFailure = null;
        SetUpdating(true);
        UpdateProgress.IsVisible = true;
        try
        {
            await UpdateCoordinator.InstallAsync(_availableUpdate, new Progress<double>(value => UpdateProgress.Value = value));
        }
        catch (BusinessException exception)
        {
            _updateFailure = F("Das Update ist fehlgeschlagen: {0}", "The update failed: {0}", exception.Message);
            UpdateMessage.Show(_updateFailure, InfoSeverity.Error);
        }
        finally
        {
            SetUpdating(false);
            UpdateProgress.IsVisible = false;
            UpdateProgress.Value = 0;
            Ui.GiveFocusBack(InstallUpdateButton, focus);
        }
    }

    /// <summary>An app MatLauncher keeps up to date: its page in the launcher.</summary>
    private void OnShowInLauncherClick(object? sender, RoutedEventArgs e) => LauncherLink.ShowInLauncher();

    private void OnReleasePageClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(UpdateService.ReleasePageUrl(AppInfo.IsLocalBuild ? "release" : AppInfo.Channel));

    // ---------------------------------------------------------------------------------------------------------------- Advanced

    private void OnSyncStatusChanged(object? sender, EventArgs e) => Ui.Post(ShowCache);

    /// <summary>The cache of the open company: how big it is, and whether it can be filled again.</summary>
    private async void ShowCache()
    {
        CacheRow.IsVisible = SyncService.Status.State is SyncState.Syncing or SyncState.Online or SyncState.Offline;
        RebuildCacheButton.IsEnabled = SyncService.Status.CanRebuild && !_isRebuilding;
        CacheSpinner.IsVisible = _isRebuilding;
        CacheRow.Description = Formats.Size(await SyncService.SizeAsync());
    }

    private async void OnRebuildCacheClick(object? sender, RoutedEventArgs e)
    {
        var focus = RebuildCacheButton.FocusWithin();
        PageMessage.Hide();
        _isRebuilding = true;
        ShowCache();
        try
        {
            if (await SyncService.RebuildAsync())
            {
                PageMessage.Show(T("Der Cache ist neu aufgebaut.", "The cache has been rebuilt."), InfoSeverity.Success);
            }
            else
            {
                PageMessage.Show(T("Der Cache wird noch gefüllt.", "The cache is still being filled."), InfoSeverity.Info);
            }
        }
        catch (BusinessException exception)
        {
            PageMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            _isRebuilding = false;
            ShowCache();
            Ui.GiveFocusBack(RebuildCacheButton, focus);
        }
    }

    private void OnOpenDataFolderClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal(AppPaths.DataDirectory);

    private void OnOpenLogFolderClick(object? sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppPaths.LogDirectory);
        Ui.OpenExternal(AppPaths.LogDirectory);
    }

    private async void OnResetClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), T("Einstellungen zurücksetzen?", "Reset settings?"),
                T("Auch die Drucker und die Eingangsordner sind danach vergessen.", "The printers and the incoming folders are forgotten too."),
                T("Zurücksetzen", "Reset"), isDestructive: true))
        {
            return;
        }

        Apply(() =>
        {
            SettingsService.Update(current => new AppSettings
            {
                FirstStartDone = current.FirstStartDone,
                WindowWidth = current.WindowWidth,
                WindowHeight = current.WindowHeight,
                IsSidebarCollapsed = current.IsSidebarCollapsed,
                AttemptedUpdateBuild = current.AttemptedUpdateBuild,
            });
            PageMessage.Show(T("Die Einstellungen sind zurückgesetzt.", "The settings have been reset."), InfoSeverity.Success);
        });
    }
}
