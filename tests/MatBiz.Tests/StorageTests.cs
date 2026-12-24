using MatDesktop;
using MatBiz.Core.Business;
using MatBiz.Core.Infrastructure;
using MatBiz.Core.Models;

namespace MatBiz.Tests;

/// <summary>What MatBiz keeps on this computer: the settings and the database, each in the data folder of the test.</summary>
public sealed class StorageTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void The_tests_stay_out_of_the_real_data_folder_also_between_two_of_them()
    {
        _data.Dispose();
        Assert.StartsWith(Path.GetTempPath(), AppPaths.DataDirectory);
    }

    [Fact]
    public void The_app_remembers_its_window_without_touching_what_the_person_chose()
    {
        SettingsService.Update(settings => settings with { Theme = ThemeChoice.Dark, Language = "en" });
        SettingsService.Remember(settings => settings with { Theme = ThemeChoice.Light, WindowWidth = 10, IsSidebarCollapsed = true });
        SettingsStore.Reset();

        var read = SettingsService.Get();
        Assert.Equal((ThemeChoice.Dark, "en", 860d, true), (read.Theme, read.Language, read.WindowWidth, read.IsSidebarCollapsed));
        Assert.Throws<BusinessException>(() => SettingsService.Update(settings => settings with { Theme = (ThemeChoice)7 }));
        Assert.Equal(ThemeChoice.Dark, SettingsService.Get().Theme);
    }

    [Fact]
    public void The_database_opens_in_the_data_folder_and_lets_its_file_go_when_it_is_closed()
    {
        Assert.StartsWith("3.", Database.Open());
        Assert.True(File.Exists(AppPaths.DatabaseFile));
        Assert.StartsWith(_data.Folder, AppPaths.DatabaseFile);
        Database.Close();
        File.Delete(AppPaths.DatabaseFile);
        Assert.False(File.Exists(AppPaths.DatabaseFile));
    }

    [Fact]
    public void A_device_key_is_protected_for_this_user()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // macOS: the Keychain, not touched by tests
        }

        DeviceKeys.UseStoreForTests(null); // Windows only protects the value, it stores nothing
        var id = Guid.NewGuid();
        var stored = DeviceKeys.Save(id, "mbz_secret");
        Assert.DoesNotContain("mbz_secret", stored);
        Assert.DoesNotContain("mbz_secret", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(stored)));
        Assert.Equal("mbz_secret", DeviceKeys.Read(id, stored));
        Assert.Null(DeviceKeys.Read(id, "bm90IHByb3RlY3RlZA=="));
    }

    [Fact]
    public void A_device_key_never_stands_on_a_command_line()
    {
        // everybody on the computer reads the command lines of its processes: only MatDesktop's key store calls the tool of the Keychain, and the key goes to its input
        var calls = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(Repository.Root, file).Split(Path.DirectorySeparatorChar).Any(folder => folder is "obj" or "bin"))
            .Where(file => File.ReadAllText(file) is var text && (text.Contains("/usr/bin/security", StringComparison.Ordinal) || text.Contains("generic-password", StringComparison.Ordinal)))
            .Select(Path.GetFileName);
        Assert.Equal(["MatTokenStore.cs"], calls);

        var (arguments, inputs) = (new List<string>(), new List<string>());
        string? kept = null;
        DeviceKeys.UseStoreForTests(new MatTokenStore(DeviceKeys.Service, MatTokenKeeper.Keychain, (args, input) =>
        {
            arguments.AddRange(args);
            inputs.Add(input ?? "");
            if (input is not null)
            {
                kept = "mbz_secret";
            }

            return (0, args.Contains("-i") ? "" : kept + "\n");
        }));
        Assert.Equal("", DeviceKeys.Save(Guid.NewGuid(), "mbz_secret")); // nothing for the row: the key is in the Keychain
        Assert.Contains(inputs, input => input.Contains("mbz_secret", StringComparison.Ordinal));
        Assert.DoesNotContain(arguments, argument => argument.Contains("mbz_secret", StringComparison.Ordinal));
    }
}
