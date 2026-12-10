using System.Text.Json;
using BadWolfTeamCity.Core;
using Xunit;

namespace BadWolfTeamCity.Core.Tests;

public sealed class PortableSettingsStoreTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private const string Server = "https://example.test/ci/";
    private string AppDirectory => Path.Combine(_root.FullName, "app");
    private string UserDirectory => Path.Combine(_root.FullName, "profile");
    private string LegacyPath => Path.Combine(UserDirectory, "settings.json");
    private string CredentialPath => Path.Combine(UserDirectory, "teamcity-credential.json");
    private PortableSettingsStore Store => new(AppDirectory, UserDirectory);

    private static ClientSettings Config => new()
    {
        Server = Server,
        ProjectId = "Demo",
        ConfigurationId = "Build",
        HistorySize = 250,
        DarkTheme = true,
        ReleaseDatabasePath = @"\\files.example.test\Shared\releases.sqlite3",
        ReleaseDatabaseReadOnly = true
    };

    private void CreateLegacy()
    {
        Directory.CreateDirectory(UserDirectory);
        File.WriteAllText(LegacyPath, JsonSerializer.Serialize(new
        {
            Config.Server, Config.ProjectId, Config.ConfigurationId, Config.HistorySize,
            Config.DarkTheme, Config.ReleaseDatabasePath, Config.ReleaseDatabaseReadOnly,
            EncryptedToken = "fake-ciphertext"
        }));
    }

    [Fact]
    public void SavesAllPortableSettingsBesideExecutableWithoutToken()
    {
        Store.Save(Config);
        Store.SaveEncryptedToken(Server, "fake-ciphertext");
        Assert.Equal(Path.Combine(AppDirectory, "settings.json"), Store.SettingsPath);
        Assert.Equal(Config, Store.Load());
        var json = File.ReadAllText(Store.SettingsPath);
        Assert.DoesNotContain("EncryptedToken", json);
        Assert.DoesNotContain("fake-ciphertext", json);
        Assert.True(File.Exists(CredentialPath));
        Assert.False(File.Exists(LegacyPath));
    }

    [Fact]
    public void CopiedSettingsLoadForAnotherUserWithoutOriginalCredential()
    {
        Store.Save(Config);
        Store.SaveEncryptedToken(Server, "fake-ciphertext");
        var other = new PortableSettingsStore(AppDirectory, Path.Combine(_root.FullName, "other-user"));
        Assert.Equal(Config, other.Load());
        Assert.Null(other.LoadEncryptedToken(Server));
    }

    [Fact]
    public void LegacySettingsAndCredentialMigrateWithoutChangingOriginal()
    {
        CreateLegacy();
        var before = File.ReadAllBytes(LegacyPath);
        Assert.Equal(Config, Store.Load());
        Assert.Equal("fake-ciphertext", Store.LoadEncryptedToken("https://EXAMPLE.test:443/ci"));
        Assert.Equal(before, File.ReadAllBytes(LegacyPath));
        Assert.DoesNotContain("EncryptedToken", File.ReadAllText(Store.SettingsPath));
        Assert.Equal(Config, Store.Load());
    }

    [Fact]
    public void ExistingPortableFileWinsOverLegacySettings()
    {
        CreateLegacy();
        var supplied = Config with { ProjectId = "Supplied", ReleaseDatabaseReadOnly = false };
        Store.Save(supplied);
        Assert.Equal(supplied, Store.Load());
        Assert.Null(Store.LoadEncryptedToken(Server));
        Assert.False(File.Exists(CredentialPath));
    }

    [Fact]
    public void CredentialIsBoundToNormalizedServerIncludingContextPath()
    {
        Store.SaveEncryptedToken(Server, "fake-ciphertext");
        Assert.Equal("fake-ciphertext", Store.LoadEncryptedToken("https://EXAMPLE.test:443/ci"));
        Assert.Null(Store.LoadEncryptedToken("https://other.example.test/ci"));
        Assert.Null(Store.LoadEncryptedToken("https://example.test/other"));
    }

    [Fact]
    public void ForgettingTokenDoesNotRestoreItOnLaterMigration()
    {
        CreateLegacy();
        Store.Load();
        Store.ForgetCredential();
        Assert.Null(Store.LoadEncryptedToken(Server));
        Assert.DoesNotContain("fake-ciphertext", File.ReadAllText(CredentialPath));
        var otherInstall = new PortableSettingsStore(Path.Combine(_root.FullName, "new-app"), UserDirectory);
        Assert.Equal(Config, otherInstall.Load());
        Assert.Null(otherInstall.LoadEncryptedToken(Server));
    }

    [Fact]
    public void NeverImportsCredentialsFromCopiedLegacyFormatPortableFile()
    {
        CreateLegacy();
        Directory.CreateDirectory(AppDirectory);
        File.Copy(LegacyPath, Store.SettingsPath);
        Assert.Equal(Config, Store.Load());
        Assert.Null(Store.LoadEncryptedToken(Server));
        Assert.DoesNotContain("EncryptedToken", File.ReadAllText(Store.SettingsPath));
    }

    [Fact]
    public void DoesNotReplaceInvalidPortableFileWithLegacySettings()
    {
        CreateLegacy();
        Directory.CreateDirectory(AppDirectory);
        File.WriteAllText(Store.SettingsPath, "not json");
        Assert.Throws<JsonException>(() => Store.Load());
        Assert.Equal("not json", File.ReadAllText(Store.SettingsPath));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
