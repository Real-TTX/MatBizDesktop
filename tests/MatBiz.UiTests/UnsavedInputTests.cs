using System.ComponentModel;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Dialogs;
using MatBiz.Pages;
using MatBiz.Tests;

namespace MatBiz.UiTests;

/// <summary>
/// Whatever ends MatBiz (an update, "Beenden", the X, "Jetzt neu starten") asks one question first: is there input that nobody saved, on the open page or on one of those behind it? In the background
/// it waits instead of asking. Nothing is really started or ended.
/// </summary>
public sealed class UnsavedInputTests : RecordWorld
{
    private readonly UpdateTests.Channel _channel = new();
    private readonly List<string> _started = [];
    private readonly IDisposable _http;
    private readonly IDisposable _installer;
    private int _exits;

    public UnsavedInputTests()
    {
        AppInfo.Pin("0.1.5", "release", buildNumber: 5);
        _http = UpdateService.UseHttpHandlerForTests(_channel);
        _installer = UpdateService.UseInstallerForTests(_started.Add);
        UpdateCoordinator.Exit = () => _exits++;
    }

    public override void Dispose()
    {
        UpdateCoordinator.Exit = UpdateCoordinator.EndProgram;
        _installer.Dispose();
        _http.Dispose();
        base.Dispose();
    }

    [AvaloniaFact]
    public async Task An_update_in_the_background_waits_until_the_input_is_saved()
    {
        var (window, contact, address) = await OpenTwoFormsAsync(typesBelow: false);
        var said = new List<string?>();
        void Listen(object? sender, UpdateCheckResult result) => said.Add(UpdateCoordinator.Announcement(result));
        UpdateCoordinator.Checked += Listen;
        try
        {
            await UpdateCoordinator.CheckInBackgroundAsync();
            await TestData.SettleAsync();
            Assert.Null(ConfirmDialog.Current); // nobody asked for it, so nobody is asked
            Assert.Same(address, window.CurrentPage);
            Assert.Equal((0, true), (_started.Count, UpdateCoordinator.IsWaitingForInput));
            Assert.Equal(["MatBiz 0.1.7 wartet, bis deine Eingaben gespeichert sind."], said);
            Assert.EndsWith(UpdateService.ManifestFileName, Assert.Single(_channel.Requests));
            await UpdateCoordinator.GoOnAfterInputAsync();
            Assert.Empty(_started);

            window.GoBack();
            await SettledAsync(window);
            WindowTests.Click(contact.SaveButton);
            await TestData.UntilAsync(() => !contact.HasUnsavedInput);
            await UpdateCoordinator.GoOnAfterInputAsync();
            Assert.Equal((1, 1, false), (_started.Count, _exits, UpdateCoordinator.IsWaitingForInput));
        }
        finally
        {
            UpdateCoordinator.Checked -= Listen;
        }

        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task An_update_waits_for_the_printer()
    {
        var window = await OpenAsync();
        var hold = new TaskCompletionSource();
        PrintQueue.Enqueue(new PrintTask("Rechnung", null, _ => hold.Task));
        await UpdateCoordinator.CheckInBackgroundAsync();
        Assert.Equal((0, true), (_started.Count, UpdateCoordinator.IsWaitingForInput));
        Assert.Equal("MatBiz 0.1.7 wartet, bis alles gedruckt ist.", UpdateCoordinator.Announcement(UpdateService.LastResult!));
        Assert.Null(ConfirmDialog.Current);

        // one a person starts asks, and goes on when the paper is out
        var installing = UpdateCoordinator.InstallAsync(UpdateService.LastResult!.Manifest!);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Empty(_started);
        hold.SetResult();
        Assert.True(await installing);
        Assert.Equal((1, 1), (_started.Count, _exits));
        WindowTests.Close(window);
    }

    /// <summary>Files dropped onto a page: nobody sends the rest of them after an update.</summary>
    [AvaloniaFact]
    public async Task An_update_waits_for_files_that_go_up()
    {
        Biz.Records().AddStock();
        var window = await OpenAsync();
        var file = Path.Combine(Data.Folder, "Rechnung.pdf");
        File.WriteAllText(file, "%PDF %%EOF");
        var held = Biz.HoldCall("POST " + FakeImports.Path);
        var sending = InboxFolderService.SendAsync([file]);
        await UpdateCoordinator.CheckInBackgroundAsync();
        Assert.Equal((0, true), (_started.Count, UpdateCoordinator.IsWaitingForInput));
        Assert.Equal("MatBiz 0.1.7 wartet, bis alle Dateien hochgeladen sind.", UpdateCoordinator.Announcement(UpdateService.LastResult!));
        held.SetResult();
        Assert.Single((await sending).Taken);
        await UpdateCoordinator.GoOnAfterInputAsync();
        Assert.Equal((1, 1), (_started.Count, _exits));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task What_is_typed_while_an_update_is_downloaded_holds_it_back()
    {
        var window = await OpenAsync();
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var contact = Assert.IsType<ContactForm>(window.CurrentPage);
        _channel.OnPackage = () =>
        {
            contact.CityBox.Text = "Laboe";
            return Task.CompletedTask;
        };
        await UpdateCoordinator.CheckInBackgroundAsync();
        Assert.Equal((0, 0, true), (_started.Count, _exits, UpdateCoordinator.IsWaitingForInput));
        Assert.Equal(0, SettingsService.Get().AttemptedUpdateBuild); // it was not tried: the next time it goes by itself
        Assert.Equal((contact, "Laboe"), (window.CurrentPage, contact.CityBox.Text));
        WindowTests.Close(window);
        Assert.False(UpdateCoordinator.IsWaitingForInput);
    }

    [AvaloniaFact]
    public async Task Nobody_types_into_a_window_that_is_about_to_end()
    {
        var start = new TaskCompletionSource();
        using var slow = UpdateService.UseSlowInstallerForTests(package =>
        {
            _started.Add(package);
            return start.Task;
        });
        var window = await OpenAsync();
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var contact = Assert.IsType<ContactForm>(window.CurrentPage);
        contact.NameBox.Focus();
        contact.NameBox.SelectAll();
        var installing = UpdateCoordinator.CheckInBackgroundAsync();
        await TestData.UntilAsync(() => _started.Count == 1);
        window.KeyTextInput("Laboe");
        window.KeyPressQwerty(PhysicalKey.Digit1, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control);
        await TestData.SettleAsync();
        Assert.Equal((contact, "Hotel Hafenblick KG", false), (window.CurrentPage, contact.NameBox.Text, contact.NameBox.IsEffectivelyEnabled));
        Assert.Contains("Update wird installiert …", Texts());
        TestData.Keep(window, "update-installing");

        // it could not start: the person goes on where they were
        start.SetException(new Win32Exception(1260, "Durch eine Richtlinie blockiert."));
        await installing;
        await TestData.SettleAsync();
        Assert.Equal((0, true), (_exits, contact.NameBox.IsFocused));
        Assert.DoesNotContain("Update wird installiert …", Texts());
        window.KeyTextInput("Laboe");
        Assert.Contains("Laboe", contact.NameBox.Text);
        WindowTests.Close(window);

        List<string?> Texts() => [.. window.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).Select(text => text.Text)];
    }

    [AvaloniaFact]
    public async Task An_update_in_the_background_waits_for_a_sign_in()
    {
        var window = await TestData.WindowAsync();
        window.ShowConnection(null);
        await TestData.SettleAsync();
        var form = Assert.IsType<ConnectionForm>(window.CurrentPage);
        form.AddressBox.Text = Server;
        await UpdateCoordinator.CheckInBackgroundAsync();
        Assert.Equal((0, true), (_started.Count, UpdateCoordinator.IsWaitingForInput));
        Assert.Equal("MatBiz 0.1.7 wartet, bis du angemeldet bist.", UpdateCoordinator.Announcement(UpdateService.LastResult!));

        var signIn = form.SignInAsync();
        await TestData.UntilAsync(() => form.CodeText.Text == FakeMatBiz.UserCode);
        await UpdateCoordinator.GoOnAfterInputAsync();
        Assert.Equal((0, true), (_started.Count, form.IsSigningIn));
        Assert.False(window.HasUnsavedInput); // who leaves by themselves is asked nothing
        Biz.Approve();
        await signIn;
        await TestData.SettleAsync();
        await UpdateCoordinator.GoOnAfterInputAsync();
        Assert.Equal((1, 1), (_started.Count, _exits));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task A_form_with_input_stays_however_far_the_person_goes()
    {
        var (window, contact, _) = await OpenTwoFormsAsync(typesBelow: false);
        for (var round = 0; round < 40; round++)
        {
            window.ShowToday(); // out of the empty form nobody is asked
            window.ShowConnections();
        }

        Assert.True(window.HasUnsavedInput);
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        window.Quit();
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Equal((contact, "Laboe", 0), (window.CurrentPage, contact.CityBox.Text, exits));
        await AnswerAsync(false);
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Installing_an_update_asks_for_the_input_behind_the_settings()
    {
        var (window, contact, _) = await OpenTwoFormsAsync(typesBelow: false);
        await UpdateCoordinator.CheckAsync();
        window.ShowSettings(SettingsPage.UpdatesTab);
        await TestData.SettleAsync();
        WindowTests.Click(window.SettingsPage.InstallUpdateButton);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Same(contact, window.CurrentPage); // what the question is about
        await AnswerAsync(false);
        Assert.Equal((contact, "Laboe", 0), (window.CurrentPage, contact.CityBox.Text, _started.Count));
        Assert.Single(_channel.Requests); // nothing was downloaded

        contact.Tabs.SelectedIndex = 1;
        await SettledAsync(window);
        WindowTests.Click(contact.Addresses.NewButton!);
        await TestData.SettleAsync();
        window.ShowSettings(SettingsPage.UpdatesTab);
        await TestData.SettleAsync();
        WindowTests.Click(window.SettingsPage.InstallUpdateButton);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => _exits == 1);
        Assert.Single(_started);
        Assert.IsType<SettingsPage>(window.CurrentPage); // where the person was
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Quitting_from_the_tray_shows_the_window_and_asks()
    {
        SettingsService.Update(settings => settings with { MinimizeToTray = true });
        var (window, contact, address) = await OpenTwoFormsAsync(typesBelow: true);
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        window.CloseToTrayOrExit(); // hides it, nothing is lost by that
        await TestData.SettleAsync();
        Assert.False(window.IsVisible);

        // the entry of the tray and of the menu of macOS go through App
        var app = App.Instance;
        using (new Field(app, "_mainWindow", window))
        using (new Field(app, "_isExiting", false))
        {
            app.Quit();
            await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        }

        Assert.Equal((true, address), (window.IsVisible, window.CurrentPage));
        await AnswerAsync(true);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null); // the one behind it has input too
        Assert.Equal((contact, 0), (window.CurrentPage, exits));
        await AnswerAsync(false);
        Assert.Equal((contact, "Laboe", 0), (window.CurrentPage, contact.CityBox.Text, exits));

        window.Quit();
        await AnswerAsync(true);
        Assert.Equal(1, exits);
        window.Hide();
        window.Quit();
        await TestData.SettleAsync();
        Assert.Equal((2, false), (exits, window.IsVisible)); // nothing to ask: it ends at once
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Closing_the_window_asks_about_every_form_with_input()
    {
        var (window, contact, address) = await OpenTwoFormsAsync(typesBelow: true);
        var exits = 0;
        window.ExitRequested += (_, _) => exits++;
        window.Close();
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Same(address, window.CurrentPage);
        await AnswerAsync(true);
        await TestData.UntilAsync(() => ConfirmDialog.Current is not null);
        Assert.Equal((contact, 0), (window.CurrentPage, exits));
        await AnswerAsync(true);
        Assert.Equal((1, false), (exits, window.HasUnsavedInput));
        WindowTests.Close(window);
    }

    [AvaloniaFact]
    public async Task Starting_again_for_another_language_asks_too()
    {
        var (window, contact, _) = await OpenTwoFormsAsync(typesBelow: false);
        var restarts = 0;
        window.RestartRequested += (_, _) => restarts++;
        window.Restart();
        await AnswerAsync(false);
        Assert.Equal((0, contact), (restarts, window.CurrentPage));
        window.Restart();
        await AnswerAsync(true);
        Assert.Equal(1, restarts);
        WindowTests.Close(window);
    }

    /// <summary>A contact with a city nobody saved, and a new address of it above that form, with a city too or without.</summary>
    private async Task<(MainWindow Window, ContactForm Contact, AddressForm Address)> OpenTwoFormsAsync(bool typesBelow)
    {
        var window = await OpenAsync();
        window.OpenRecord(ContactService.Type, Hotel);
        await SettledAsync(window);
        var contact = Assert.IsType<ContactForm>(window.CurrentPage);
        contact.CityBox.Text = "Laboe";
        contact.Tabs.SelectedIndex = 1;
        await SettledAsync(window);
        WindowTests.Click(contact.Addresses.NewButton!);
        await TestData.SettleAsync();
        var address = Assert.IsType<AddressForm>(window.CurrentPage);
        address.CityBox.Text = typesBelow ? "Plön" : "";
        return (window, contact, address);
    }

    /// <summary>A field of the running app is another one for a moment.</summary>
    private sealed class Field : IDisposable
    {
        private readonly object _owner;
        private readonly FieldInfo _field;
        private readonly object? _before;

        public Field(object owner, string name, object? value)
        {
            (_owner, _field) = (owner, owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!);
            _before = _field.GetValue(owner);
            _field.SetValue(owner, value);
        }

        public void Dispose() => _field.SetValue(_owner, _before);
    }
}
