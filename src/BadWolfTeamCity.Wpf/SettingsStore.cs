using System.IO;
using System.Security.Cryptography;
using System.Text;
using BadWolfTeamCity.Core;

namespace BadWolfTeamCity.Wpf;

internal static class SettingsStore
{
    private static string UserDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BadWolfTeamCity");

    private static PortableSettingsStore Store => new(AppContext.BaseDirectory, UserDirectory);

    public static string DefaultReleaseDatabasePath => Path.Combine(UserDirectory, "releases.sqlite3");

    public static ReleaseStore CreateReleaseStore(string? configuredPath, bool readOnly) =>
        ReleaseStore.ForLocation(DefaultReleaseDatabasePath, configuredPath, readOnly);

    public static ClientSettings Load() => Store.Load();

    public static void Save(ClientSettings settings) => Store.Save(settings);

    public static string? LoadToken(string server)
    {
        var encrypted = Store.LoadEncryptedToken(server);
        return string.IsNullOrEmpty(encrypted) ? null :
            Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(encrypted),
                null, DataProtectionScope.CurrentUser));
    }

    public static void RememberToken(string server, string token) =>
        Store.SaveEncryptedToken(server,
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(token),
                null, DataProtectionScope.CurrentUser)));

    public static void ForgetToken() => Store.ForgetCredential();
}
