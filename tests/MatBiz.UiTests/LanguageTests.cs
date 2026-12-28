using System.Text.RegularExpressions;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using MatDesktop;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;
using MatBiz.Dialogs;
using MatBiz.Pages;

namespace MatBiz.UiTests;

/// <summary>The tests that switch the language of the process run alone: every other test reads the German texts.</summary>
[CollectionDefinition(nameof(LanguageCollection), DisableParallelization = true)]
public sealed class LanguageCollection;

/// <summary>
/// MatBiz in English (MatDesign docs/LANGUAGES.md, section 6): every page and tab shows no German text: no ä, ö, ü or ß and none of the German words of
/// <see cref="GermanWord"/>; the dialog after a crash or a hang and its report as well. The texts read are what a person reads or hears: text blocks, contents and headers, watermarks, tooltips, names for a screen reader, and the
/// titles, descriptions, labels and hints of MatDesktop's rows and fields.
/// </summary>
[Collection(nameof(LanguageCollection))]
public sealed partial class LanguageTests : IDisposable
{
    /// <summary>German on purpose: the name of a language in itself.</summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal) { "Deutsch" };

    /// <summary>Places of the sample company: data of the server, no text of the program.</summary>
    private static readonly string[] Places = ["Lübeck", "Kaistraße", "Mühlenweg", "Am Fördeufer", "Speicherstraße"];

    private readonly TestData _data;

    public LanguageTests()
    {
        App.ApplyLanguage("en");
        _data = new TestData();
    }

    public void Dispose()
    {
        App.ApplyLanguage("de");
        _data.Dispose();
    }

    [GeneratedRegex(@"[äöüÄÖÜß]|\b(?:und|oder|nicht|noch|kein|keine|keinen|mit|ohne|für|bei|auf|von|vom|zum|zur|der|die|das|den|dem|des|ist|sind|wird|werden|alle|wurde|Zeit|Sekunden|Danach|Einstellungen|Speichern|Abbrechen|Ordner|Datei|Dateien|Neu|Strg|Uhr|Anmelden|Trennen|Verbindungen?)\b")]
    private static partial Regex GermanWord();

    [AvaloniaFact]
    public async Task Every_page_speaks_english()
    {
        Assert.False(MatLanguage.IsGerman);
        ModulePages.RegisterKinds();
        ModulePages.Register();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var window = await TestData.WindowAsync();

        async Task Look(string where, Window? at = null)
        {
            await TestData.SettleAsync(4);
            foreach (var text in TextsOf(at ?? window).Where(text => !Allowed.Contains(text) && GermanWord().IsMatch(Places.Aggregate(text, (rest, place) => rest.Replace(place, "", StringComparison.Ordinal)))))
            {
                found.Add($"{where}: {text}");
            }
        }

        await Look("Today, no server");
        window.ShowConnections();
        await Look("Connections, none");
        window.ShowConnection(null);
        var form = (ConnectionForm)window.CurrentPage!;
        await Look("Connection, new");
        form.ShowSample("https://biz.example.com", new MatDeviceStart("", "WXYZ-1234", "https://biz.example.com", 5, 600));
        await Look("Connection, code");
        window.ShowCloud();
        await Look("MatCloud, not signed in");
        ((CloudForm)window.CurrentPage!).ShowSample(new CloudCode("ABCD-EFGH", "https://cloud.example.com"));
        await Look("MatCloud, code");
        window.ShowToday();
        foreach (var offered in new[] { SampleCompany.OfferedServers, [SampleCompany.OfferedServers[0]] })
        {
            CloudService.ShowSample(SampleCompany.Cloud, offered);
            await Look($"Today, {offered.Count} servers from MatCloud");
        }

        CloudService.ShowSample(null);
        Session.OpenSample();
        window.ShowToday();
        await TestData.UntilAsync(() => window.CurrentPage is TodayPage { Rows: 5 });
        await Look("Today");
        window.ShowSearch();
        await Look("Search");
        var search = (SearchPage)window.CurrentPage!;
        foreach (var words in new[] { "nord", "xylophone" })
        {
            search.Field.Text = words;
            await TestData.UntilAsync(() => !search.IsLoading);
            await Look($"Search, {words}");
        }

        foreach (var (page, show) in WindowTests.ModulePagesOf(window))
        {
            show();
            await TestData.UntilAsync(() => !window.IsLoading);
            await Look(page.Name);
            var tabs = (window.CurrentPage as ContactForm)?.Tabs ?? (window.CurrentPage as ItemForm)?.Tabs ?? (window.CurrentPage as DocumentForm)?.Tabs ?? (window.CurrentPage as DeliveryForm)?.Tabs;
            for (var tab = 1; tab < tabs?.ItemCount; tab++)
            {
                tabs.SelectedIndex = tab;
                await TestData.UntilAsync(() => !window.IsLoading);
                await Look($"{page.Name}, tab {tab}");
            }
        }

        Session.OpenSample(null, "home", "menu");
        window.ShowToday();
        await TestData.UntilAsync(() => !window.IsLoading);
        await Look("Today without its endpoint");
        Session.OpenSample();
        window.ShowConnection(SampleCompany.Connection.Id);
        await Look("Connection");
        window.ShowConnections();
        await Look("Connections");
        foreach (var state in new[] { CloudState.Connected, CloudState.Lost, CloudState.SwitchedOff })
        {
            CloudService.ShowSample(SampleCompany.Cloud with { State = state, Notice = "In the words of MatCloud." }, SampleCompany.OfferedServers);
            foreach (var show in new Action[] { window.ShowConnections, window.ShowCloud })
            {
                show();
                await Look($"MatCloud, {state}");
            }
        }

        var disconnectCloud = CloudViews.DisconnectAsync(window, CloudService.Account!);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        await Look("Disconnect MatCloud", ConfirmDialog.Current!);
        ConfirmDialog.Current!.Answer(true);
        await TestData.UntilAsync(() => ConfirmDialog.Current is { LinkButton: not null });
        await Look("Disconnect MatCloud only here", ConfirmDialog.Current!);
        ConfirmDialog.Current!.Answer(true);
        Assert.True(await disconnectCloud);
        foreach (var state in new[] { ConnectionState.Lost, ConnectionState.Refused })
        {
            AppStore.SetState(SampleCompany.Connection.Id, SampleCompany.Connection.KeyId, state);
            foreach (var show in new Action[] { window.ShowToday, window.ShowConnections, () => window.ShowConnection(SampleCompany.Connection.Id) })
            {
                show();
                await Look($"{state}");
            }
        }

        // the two questions of "Disconnect": the sample has no key, so the server cannot confirm it
        AppStore.SetState(SampleCompany.Connection.Id, SampleCompany.Connection.KeyId, ConnectionState.Connected);
        var disconnect = ConnectionViews.DisconnectAsync(window, ConnectionService.Current!);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        await Look("Disconnect", ConfirmDialog.Current!);
        ConfirmDialog.Current!.Answer(true);
        await TestData.UntilAsync(() => ConfirmDialog.Current is { LinkButton: not null });
        await Look("Disconnect only here", ConfirmDialog.Current!);
        ConfirmDialog.Current!.Answer(true);
        Assert.True(await disconnect);

        foreach (var tab in new[] { SettingsPage.GeneralTab, SettingsPage.PrintingTab, SettingsPage.InboxTab, SettingsPage.UpdatesTab, SettingsPage.AdvancedTab })
        {
            window.ShowSettings(tab);
            await Look($"Settings, {tab}");
        }

        window.ShowAbout();
        await Look("About");

        // MatBiz hung last time: the dialog shows the whole report
        var report = ProblemReports.WriteHang(TimeSpan.FromSeconds(9), withDump: false)!;
        ProblemReports.AppendRecovery(report, TimeSpan.FromSeconds(12));
        var dialog = ProblemReportDialog.ShowUnseen()!;
        await TestData.SettleAsync(4);
        Assert.Contains(TextsOf(dialog), text => text.Contains("MatBiz did not respond for 9 seconds.", StringComparison.Ordinal));
        await Look("Problem report", dialog);
        dialog.Close();
        WindowTests.Close(window);
        Assert.True(found.Count == 0, "German texts in the English program:\n" + string.Join("\n", found));
    }

    /// <summary>What a person reads or hears in a window, as it is drawn now.</summary>
    private static IEnumerable<string> TextsOf(Window window) => window.GetVisualDescendants().OfType<Control>()
        .Concat(window.GetLogicalDescendants().OfType<Control>())
        .Where(control => control.IsEffectivelyVisible)
        .Distinct()
        .SelectMany(TextsOf)
        .Where(text => !string.IsNullOrWhiteSpace(text))
        .Select(text => text!.Trim());

    private static IEnumerable<string?> TextsOf(Control control)
    {
        yield return AutomationProperties.GetName(control);
        yield return ToolTip.GetTip(control) as string;
        switch (control)
        {
            case TextBlock block:
                yield return block.Text;
                break;
            case TextBox box:
                yield return box.Watermark;
                yield return box.IsReadOnly ? box.Text : null; // a text of the program, not of the person
                break;
            case MatSettingRow row:
                yield return row.Title;
                yield return row.Description;
                break;
            case MatFormField field:
                yield return field.Label;
                yield return field.Hint;
                break;
            case HeaderedContentControl headered:
                yield return headered.Header as string;
                yield return headered.Content as string;
                break;
            case ContentControl content:
                yield return content.Content as string;
                break;
        }
    }
}
