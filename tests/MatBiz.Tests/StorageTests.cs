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
        Assert.Equal((ThemeChoice.Dark, "en", 960d, true), (read.Theme, read.Language, read.WindowWidth, read.IsSidebarCollapsed));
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

        TokenStore.UseMemoryForTests(false);
        var stored = TokenStore.Save("test", "mbz_secret");
        Assert.DoesNotContain("mbz_secret", stored);
        Assert.DoesNotContain("mbz_secret", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(stored)));
        Assert.Equal("mbz_secret", TokenStore.Read("test", stored));
        Assert.Null(TokenStore.Read("test", "bm90IHByb3RlY3RlZA=="));
    }

    [Fact]
    public void A_device_key_never_stands_on_a_command_line()
    {
        // everybody on the computer reads the command lines of its processes; the Keychain is asked through Security.framework (MacKeychain)
        var offenders = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(Repository.Root, file).Split(Path.DirectorySeparatorChar).Any(folder => folder is "obj" or "bin"))
            .Where(file => File.ReadAllText(file) is var text && (text.Contains("\"/usr/bin/security\"", StringComparison.Ordinal) || text.Contains("generic-password\"", StringComparison.Ordinal)))
            .Select(Path.GetFileName);
        Assert.Empty(offenders);
    }

    [Fact]
    public void The_answers_of_the_Keychain_add_replace_find_and_remove_a_key()
    {
        // answers as SecItemAdd, SecItemUpdate, SecItemCopyMatching and SecItemDelete do
        string? stored = null;
        void Save(string key) => KeychainAnswer.Save(
            add: () =>
            {
                if (stored is not null)
                {
                    return KeychainAnswer.DuplicateItem;
                }

                stored = key;
                return KeychainAnswer.Success;
            },
            update: () =>
            {
                stored = key;
                return KeychainAnswer.Success;
            });

        Save("first");
        Assert.Equal("first", stored);
        Save("second"); // the device was connected again
        Assert.Equal("second", stored);
        Assert.True(KeychainAnswer.WasFound(KeychainAnswer.Success));
        Assert.False(KeychainAnswer.WasFound(KeychainAnswer.ItemNotFound));
        Assert.True(KeychainAnswer.WasRemoved(KeychainAnswer.Success));
        Assert.False(KeychainAnswer.WasRemoved(KeychainAnswer.ItemNotFound));

        // a locked Keychain (-25308) and a person who refuses (-128) are neither "stored" nor "there is none"
        const int locked = -25308, refused = -128;
        Assert.Contains("-25308", Assert.Throws<InvalidOperationException>(() => KeychainAnswer.Save(() => locked, () => KeychainAnswer.Success)).Message);
        Assert.Throws<InvalidOperationException>(() => KeychainAnswer.Save(() => KeychainAnswer.DuplicateItem, () => refused));
        Assert.Throws<InvalidOperationException>(() => KeychainAnswer.WasFound(refused));
        Assert.Throws<InvalidOperationException>(() => KeychainAnswer.WasRemoved(locked));
    }
}
