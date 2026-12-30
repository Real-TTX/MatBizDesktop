using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MatDesktop;
using MatBiz.Controls;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;

namespace MatBiz.Pages;

/// <summary>What MatBiz is ("MatBiz Desktop 0.1.0 · Windows"), its channel and build, the system, where the data lives and the licences.</summary>
public partial class AboutPage : UserControl
{
    public AboutPage()
    {
        InitializeComponent();
        ProductText.Text = $"{AppInfo.AboutName} {AppInfo.Version} · {AppInfo.PlatformName}";
        BuildText.Text = AppInfo.BuildNumber > 0 ? $"#{AppInfo.BuildNumber}" : "–";
        ChannelText.Text = AppInfo.Channel switch { "release" => T("Release (stabil)", "Release (stable)"), "nightly" => T("Nightly (Vorschau)", "Nightly (preview)"), _ => T("Lokaler Build", "Local build") };
        SystemText.Text = $"{RuntimeInformation.OSDescription} ({UpdateService.PlatformKey}), .NET {Environment.Version}";
        DataText.Text = AppPaths.DataDirectory;
        Ui.WhileShown(this, () => UpdateCoordinator.Checked += OnUpdateChecked, () => UpdateCoordinator.Checked -= OnUpdateChecked, RefreshUpdate);
    }

    private void OnUpdateChecked(object? sender, UpdateCheckResult result) => Ui.Post(RefreshUpdate);

    /// <summary>What the last update check found; the button leads to Einstellungen › Updates (install or check there).</summary>
    private void RefreshUpdate()
    {
        var result = UpdateService.LastResult;
        var available = result is { IsUpdateAvailable: true, Manifest: not null };
        var canInstall = result is { CanInstall: true };
        UpdateTitle.Text = available ? F("Version {0} ist verfügbar", "Version {0} is available", result!.Manifest!.Version) : "Updates";
        UpdateText.Text = available
            ? canInstall ? T("Installieren dauert nur einen Moment.", "Installing takes only a moment.") : result!.Message
            : AppInfo.IsLocalBuild
                ? MatVersion.LocalNote(AppInfo.Channel)
                : result is null
                    ? T("Noch nicht geprüft.", "Not checked yet.")
                    : F("{0} Zuletzt geprüft: {1}.", "{0} Last checked: {1}.", result.Message, Formats.When(UpdateService.LastCheck));
        UpdateLabel.Icon = available ? "download" : "refresh";
        UpdateLabel.Text = !available
            ? T("Nach Updates suchen …", "Check for updates …")
            : canInstall ? T("Update installieren …", "Install update …") : T("Zu den Updates …", "Go to the updates …");
        if (available)
        {
            UpdateButton.Themed("MatButton.Primary");
        }
        else
        {
            UpdateButton.ClearValue(ThemeProperty);
        }

        UpdateIcon.Use(MatIcon.ForegroundProperty, available ? "Mat.AccentText" : "Mat.TextMuted");
    }

    private void OnUpdateClick(object? sender, RoutedEventArgs e) => Ui.MainOf(this)?.Main.ShowSettings(SettingsPage.UpdatesTab);

    private void OnGitHubClick(object? sender, RoutedEventArgs e) => Ui.OpenExternal($"https://github.com/{AppInfo.Repository}");

    private void OnBackClick(object? sender, RoutedEventArgs e) => Ui.MainOf(this)?.GoBack();
}
