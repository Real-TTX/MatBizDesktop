using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using MatBiz.Contracts.Client;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz;

/// <summary>
/// "MatBiz.exe --self-test &lt;report file&gt;": the published program checks itself – everything trimming or single-file packaging could break silently: the JSON of
/// the settings and the update manifest, SQLite, the DTOs of MatBiz.Contracts, the install options, the protected token store, Windows shortcuts (COM) and every
/// window with its bindings. It runs in a fresh temporary data folder (Program sets it), never touches the user's data, writes a report and ends with exit code 0
/// (all passed) or 1. CI runs it on every Windows build. "--headless" behind it runs the same checks without a window on the screen.
/// </summary>
internal static class SelfTest
{
    public const string Argument = "--self-test";
    public const string HeadlessArgument = "--headless";

    public static async Task<int> RunAsync(string reportPath)
    {
        App.ApplyLanguage(MatDesktop.MatLanguage.German);
        var report = new StringBuilder($"MatBiz {AppInfo.Version} self test, data folder {AppPaths.DataDirectory}{Environment.NewLine}");
        var failures = 0;

        async Task Check(string name, Func<Task<string>> check)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var note = await check();
                report.AppendLine($"ok    {name} ({watch.ElapsedMilliseconds} ms){(note.Length > 0 ? " – " + note : "")}");
            }
            catch (Exception exception)
            {
                failures++;
                report.AppendLine($"FAIL  {name}: {exception}");
            }
        }

        await Check("settings (JSON)", () =>
        {
            SettingsService.Update(settings => settings with { Theme = ThemeChoice.Dark, CheckForUpdates = false });
            SettingsStore.Reset();
            Ensure(SettingsService.Get() is { Theme: ThemeChoice.Dark, CheckForUpdates: false }, "settings did not survive a save");
            return Task.FromResult("");
        });

        await Check("update manifest (JSON)", async () =>
        {
            const string json = """{"version":"0.1.9-20261214","channel":"release","buildNumber":9,"setup":"MatBizSetup.exe","sha256":"AB","packages":{"win-x64":{"file":"MatBizSetup.exe","sha256":"AB"}}}""";
            var manifest = await new StringContent(json, Encoding.UTF8, "application/json").ReadFromJsonAsync<UpdateManifest>();
            Ensure(manifest is { BuildNumber: 9 } && UpdateService.PackageFor(manifest, "win-x64")?.File == "MatBizSetup.exe", "manifest not read");
            return "";
        });

        await Check("database (SQLite)", () => Task.FromResult($"SQLite {Database.Open()}"));

        await Check("MatBiz.Contracts (DTO, JSON)", () =>
        {
            var sent = SampleMe();
            var json = JsonSerializer.Serialize(sent, MatBizJson.Default.MeDto);
            var back = JsonSerializer.Deserialize(json, MatBizJson.Default.MeDto);
            Ensure(back is not null && JsonSerializer.Serialize(back, MatBizJson.Default.MeDto) == json && json.Contains("Klangwerk HiFi GmbH", StringComparison.Ordinal), "MeDto did not come back as it was sent");
            return Task.FromResult($"{json.Length} characters");
        });

        await Check("install options (installer.json, arguments)", () =>
        {
            Ensure(InstallerOptions.Config is { Autostart: not null, DesktopShortcut: not null, AutomaticUpdates: not null, MinimizeToTray: not null }, "installer.json not read");
            var request = InstallerOptions.Parse([InstallerOptions.QuietArgument, "--autostart=no", "--desktop-shortcut=yes"]);
            Ensure(request is { Action: SetupAction.Install, Choices: { Autostart: false, DesktopShortcut: true } }, "arguments not read");
            return Task.FromResult("");
        });

        await Check("token store", () =>
        {
            var id = Guid.NewGuid();
            var stored = DeviceKeys.Save(id, "geheim");
            try
            {
                Ensure(DeviceKeys.Read(id, stored) == "geheim", "token not read back");
            }
            finally
            {
                DeviceKeys.Delete(id);
            }

            return Task.FromResult("");
        });

        if (OperatingSystem.IsWindows())
        {
            await Check("shortcut (COM)", () =>
            {
                var link = Path.Combine(AppPaths.DataDirectory, "MatBiz.lnk");
                Core.Platform.Windows.ShellLink.Write(link, App.ExecutablePath, AppPaths.DataDirectory, "Self test", App.ExecutablePath);
                Ensure(File.Exists(link) && new FileInfo(link).Length > 0, "no .lnk written");
                return Task.FromResult("");
            });
        }

        await Check("windows and bindings", async () =>
        {
            var window = new MainWindow();
            window.ShowFromTray();
            await Settle(20);
            Ensure(window.CurrentPage is Pages.StartPage, "the start page is not the first one");
            foreach (var tab in new[] { Pages.SettingsPage.GeneralTab, Pages.SettingsPage.UpdatesTab, Pages.SettingsPage.AdvancedTab })
            {
                window.ShowSettings(tab);
                await Settle();
            }

            window.ShowAbout();
            await Settle();
            if (OperatingSystem.IsWindows())
            {
                foreach (var isUninstall in new[] { false, true })
                {
                    var setup = Setup.MatBizSetup.Create(isUninstall, isUpdate: false, installedVersion: null, InstallService.ProgramFolder, _ => Task.CompletedTask);
                    setup.Show();
                    await Settle();
                    setup.Close();
                }
            }

            ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false);
            var problem = Dialogs.ProblemReportDialog.ShowUnseen();
            Ensure(problem is not null, "the problem report was not shown");
            await Settle();
            problem!.Close();

            var question = Dialogs.ConfirmDialog.AskAsync(window, "Self test", "Self test", "OK");
            await Settle();
            Dialogs.ConfirmDialog.Current!.Answer(true);
            Ensure(await question, "the question was not answered");

            window.IsExiting = true;
            window.Close();
            return "";
        });

        report.AppendLine(failures == 0 ? "PASSED" : $"FAILED ({failures})");
        await File.WriteAllTextAsync(reportPath, report.ToString(), Encoding.UTF8);

        // The temporary data folder goes again (unless the report was written into it).
        Database.Close();
        if (!Path.GetFullPath(reportPath).StartsWith(Path.GetFullPath(AppPaths.DataDirectory), StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Directory.Delete(AppPaths.DataDirectory, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return failures == 0 ? 0 : 1;
    }

    /// <summary>An answer of <c>GET me</c> with every part filled.</summary>
    private static MeDto SampleMe()
    {
        var company = Guid.NewGuid();
        return new MeDto(
            new MePersonDto(Guid.NewGuid(), "Anna Beispiel", "anna@example.com", "de", "Europe/Berlin"),
            new MeDeviceDto(Guid.NewGuid(), "matbiz-desktop", AppInfo.MachineName),
            new MeServerDto("MatBiz", "0.1.0", AppClock.UtcNow),
            [new MeCompanyChoiceDto(company, "Klangwerk HiFi GmbH")],
            new MeCompanyDto(company, "Klangwerk HiFi GmbH", "DE", "EUR"),
            ["contacts.view"],
            [new MeModuleDto("contacts", "Kontakte", "sales", "users", 10)],
            ["contacts.groups"]);
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static async Task Settle(int rounds = 10)
    {
        for (var round = 0; round < rounds; round++)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            await Task.Delay(30);
        }
    }
}
