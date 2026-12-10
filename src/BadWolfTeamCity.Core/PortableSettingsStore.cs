using System.Text.Json;

namespace BadWolfTeamCity.Core;

/// <summary>Shareable configuration beside the application and private encrypted credentials per Windows profile.</summary>
public sealed class PortableSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _legacyPath;
    private readonly string _credentialPath;

    public string SettingsPath { get; }

    public PortableSettingsStore(string applicationDirectory, string userDirectory)
    {
        SettingsPath = Path.GetFullPath(Path.Combine(applicationDirectory, "settings.json"));
        _legacyPath = Path.GetFullPath(Path.Combine(userDirectory, "settings.json"));
        _credentialPath = Path.GetFullPath(Path.Combine(userDirectory, "teamcity-credential.json"));
    }

    private sealed record StoredCredential(string Server, string EncryptedToken);

    public ClientSettings Load()
    {
        // A supplied portable configuration always takes precedence over old
        // settings. Never import credentials from someone else's portable file.
        if (File.Exists(SettingsPath))
        {
            var json = File.ReadAllText(SettingsPath);
            var settings = DeserializeSettings(json);
            // Handle an installation whose executable is in the old settings
            // directory, and remove any obsolete credential property on disk.
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("EncryptedToken", out _))
            {
                if (string.Equals(SettingsPath, _legacyPath, StringComparison.OrdinalIgnoreCase))
                    ImportLegacyCredential(json, settings);
                Save(settings);
            }
            return settings;
        }

        if (!File.Exists(_legacyPath)) return new ClientSettings();

        var legacyJson = File.ReadAllText(_legacyPath);
        var migrated = DeserializeSettings(legacyJson);
        ImportLegacyCredential(legacyJson, migrated);

        // Write the portable file before returning the migrated configuration.
        // Leave the original legacy file untouched as a rollback backup.
        WriteAtomic(SettingsPath, migrated, overwrite: false);
        return migrated;
    }

    private static ClientSettings DeserializeSettings(string json) =>
        JsonSerializer.Deserialize<ClientSettings>(json)
        ?? throw new InvalidDataException("The settings file must contain a JSON object.");

    private void ImportLegacyCredential(string json, ClientSettings settings)
    {
        // An existing private credential file, even one containing null after
        // ForgetCredential, prevents a legacy token from being resurrected.
        if (File.Exists(_credentialPath)) return;
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("EncryptedToken", out var value) ||
            value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()) ||
            string.IsNullOrWhiteSpace(settings.Server)) return;

        string server;
        try { server = TeamCityClient.NormalizeServer(settings.Server).AbsoluteUri; }
        catch (ArgumentException) { return; }
        catch (InvalidOperationException) { return; }
        WriteAtomic(_credentialPath, new StoredCredential(server, value.GetString()!), overwrite: false);
    }

    public void Save(ClientSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        WriteAtomic(SettingsPath, settings);
    }

    public string? LoadEncryptedToken(string server)
    {
        if (string.IsNullOrWhiteSpace(server) || !File.Exists(_credentialPath)) return null;
        var credential = JsonSerializer.Deserialize<StoredCredential>(File.ReadAllText(_credentialPath));
        if (credential is null) return null;
        var normalized = TeamCityClient.NormalizeServer(server).AbsoluteUri;
        return string.Equals(credential.Server, normalized, StringComparison.Ordinal) ? credential.EncryptedToken : null;
    }

    public void SaveEncryptedToken(string server, string encryptedToken)
    {
        if (string.IsNullOrWhiteSpace(encryptedToken))
            throw new ArgumentException("An encrypted token is required.", nameof(encryptedToken));
        var normalized = TeamCityClient.NormalizeServer(server).AbsoluteUri;
        WriteAtomic(_credentialPath, new StoredCredential(normalized, encryptedToken));
    }

    // Keep an empty private file as a migration marker; no token survives.
    public void ForgetCredential() => WriteAtomic<StoredCredential?>(_credentialPath, null);

    private static void WriteAtomic<T>(string path, T value, bool overwrite = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(value, JsonOptions));
            File.Move(temp, path, overwrite);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
