using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BadWolfTeamCity.Core;

namespace BadWolfTeamCity.Wpf;

internal sealed record ClientSettings
{
    public string Server { get; init; } = "";
    public string? EncryptedToken { get; init; }
    public string? ProjectId { get; init; }
    public string? ConfigurationId { get; init; }
    public int HistorySize { get; init; } = 100;
    public bool DarkTheme { get; init; }
    public string? ReleaseDatabasePath { get; init; }
    public bool ReleaseDatabaseReadOnly { get; init; }
}

internal static class SettingsStore
{
    private static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BadWolfTeamCity");

    private static string FilePath => Path.Combine(SettingsDirectory, "settings.json");

    public static string DefaultReleaseDatabasePath => Path.Combine(SettingsDirectory, "releases.sqlite3");

    public static ReleaseStore CreateReleaseStore(string? configuredPath, bool readOnly) =>
        ReleaseStore.ForLocation(DefaultReleaseDatabasePath, configuredPath, readOnly);

    public static ClientSettings Load() => File.Exists(FilePath)
        ? JsonSerializer.Deserialize<ClientSettings>(File.ReadAllText(FilePath)) ?? new()
        : new();

    public static string Encrypt(string token) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token),
            null, DataProtectionScope.CurrentUser));

    public static string Decrypt(string encrypted) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(encrypted),
            null, DataProtectionScope.CurrentUser));

    public static void Save(ClientSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
