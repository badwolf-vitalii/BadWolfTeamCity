namespace BadWolfTeamCity.Kit.Abstractions;

/// <summary>Implement this interface in a locally installed, trusted kit builder DLL.</summary>
public interface IKitBuilder
{
    /// <summary>
    /// Called for the selected release on the UI dispatcher. Do not block it.
    /// Return null for cancellation or no completed kit. A successful result is
    /// presented as an unsaved local kit path, not committed to the database.
    /// The implementation owns packaging, destination selection and cleanup.
    /// </summary>
    Task<KitBuildResult?> BuildAsync(KitBuildContext context,
        IProgress<string> progress, CancellationToken cancellationToken);
}

public sealed record KitBuildContext(KitBuildInfo Build, KitReleaseInfo Release,
    IKitArtifactSource Artifacts);

public sealed record KitBuildInfo(string Server, long Id, string ConfigurationId,
    string Configuration, string Version, string BuildNumber, string Branch,
    string Revision, string Status, string State);

public sealed record KitReleaseInfo(Guid Id, string Configuration, string JiraRelease,
    string ConfluenceReleaseNotes, string ExistingKit);

/// <summary>Absolute filesystem path of the prepared local kit.</summary>
public sealed record KitBuildResult(string KitLocation)
{
    public KitPublicationInfo? Publication { get; init; }
}

/// <summary>Provider-defined profile and effective kit version, not necessarily the original build version.</summary>
public sealed record KitPublicationInfo(string Profile, string Version);

/// <summary>Optional publishing capability of the installed kit provider.</summary>
public interface IKitPublisher
{
    /// <summary>
    /// Called on the UI dispatcher. The provider owns destination selection,
    /// naming, copying and cleanup. Return null if cancelled. Do not modify
    /// release metadata directly. Return the published directory, not the file.
    /// </summary>
    Task<KitPublishResult?> PublishAsync(KitPublishContext context,
        IProgress<string> progress, CancellationToken cancellationToken);
}

public sealed record KitPublishContext(string LocalKit, KitPublicationInfo? Publication,
    KitBuildInfo Build, KitReleaseInfo Release);
public sealed record KitPublishResult(string KitDirectory);

/// <summary>Opaque artifact IDs are scoped to this build and this invocation.</summary>
public sealed record KitArtifact(string Id, string Name, long? Size, bool CanDownload, bool CanBrowse);
public sealed record KitDownloadProgress(long BytesReceived, long? TotalBytes);

public interface IKitArtifactSource
{
    /// <summary>List the root, or the children of a previously returned browseable artifact.</summary>
    Task<IReadOnlyList<KitArtifact>> ListAsync(string? folderId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Download a previously returned downloadable artifact to an explicit local destination.</summary>
    Task DownloadAsync(string artifactId, string destination,
        IProgress<KitDownloadProgress>? progress = null, CancellationToken cancellationToken = default);
}
