# BadWolfTeamCity

A Windows desktop client for TeamCity. Connect to a TeamCity server from your own network, browse accessible projects and build configurations, inspect recent builds from all branches, open build pages, download build artifacts, associate release links with builds, and export the displayed build history.

## Version 0.6.0

Artifact downloads now run independently of the artifact browser and can be managed from the Downloads window (Ctrl+J), including concurrent transfers, progress, cancellation and access to saved files. Exiting the application or entering read-only mode with active downloads requires confirmation and waits for cleanup. New build notifications restore the application and select the corresponding build directly in the build history, including builds outside the current history limit.

The optional kit generation and publication integration introduced in version 0.5.0 remains compatible with kit contract version 1.1.0. No provider is required to use the standard build and release features.

## Requirements

- Windows 10 version 1809 or later, or Windows 11
- To run a framework-dependent build: .NET 8 Desktop Runtime
- To build from source: .NET 8 SDK and Visual Studio 2022 with the .NET desktop development workload. The WPF project targets `net8.0-windows10.0.19041.0` for Windows notification APIs and declares Windows 10 build 17763 as its minimum supported OS platform version.
- For editors: network access to TeamCity (including a VPN if required) and an access token with the required project permissions
- For offline viewers: access to a populated shared release database; no TeamCity account or token required

## Getting started

1. Open `src/BadWolfTeamCity.sln` in Visual Studio.
2. Run `BadWolfTeamCity.Wpf`.
3. Enter the HTTPS base URL of your TeamCity server (including its context path, if applicable).
4. Create an access token in TeamCity under **My Settings & Tools → Access Tokens** and enter it in the password field.
5. Optionally select **Remember token on this PC**, then click **Connect**.
6. Select a project and build configuration (or all configurations). Choose the history size and use the filter to narrow the results.

After connecting, the connection settings collapse automatically. Use **Connection...** in the header to reopen them. The header's **Dark / Light** switch changes the appearance of both the main window and artifact browser; the selected theme is remembered between launches, even before connecting. In connected/editor mode, minimizing the main window hides it in the Windows notification area. Double-click the tray icon or select **Open** from its context menu to restore the previous normal or maximized window state and bring the window (or its active modal dialog) forward, subject to Windows foreground activation rules. Select **Exit** in the tray menu or close the main window to quit. Read-only viewers minimize normally to the taskbar and do not run a tray monitor.

F5 refreshes the build history; F3 focuses its filter. Alt+O (**Open in TeamCity**) opens the selected build in your browser, Alt+A opens its artifacts, Alt+R edits its release links, and Alt+E exports the visible build history. Double-click a build to open its Release dialog. **Export JSON** saves the currently displayed rows, including their build numbers and revisions when available. The Version column and exported Version field use the final segment after # (or the full number when # is absent). Branch-labelled versions in the form `major.minor.patch-branch.counter` are normalized to `major.minor.patch.counter`, e.g. `1.2.3-release.45` becomes `1.2.3.45`. Only recognized numeric versions (three or four components, including the branch-labelled format above) are shown in Version. Temporary counters, hashes, unresolved parameters, missing or malformed versions remain blank; the original Build number is always preserved. The displayed version updates when the editor retrieves the final number from TeamCity; read-only viewers see the updated cached version after refreshing. The original Branch is also preserved, and the filter matches the normalized version. These are not independently verified assembly versions.

Select a build and click **Artifacts...** to browse the published files. Open folders with **Browse** or by double-clicking; use **Back** to return. Select a file and click **Download...** to choose its destination. Archives are downloaded as published, without automatic extraction. Downloads stream directly to a temporary file next to the destination and are moved into place only after successful completion. Artifact transfers run in the background independently of the artifact browser and the current TeamCity connection. Closing the artifact browser only cancels its pending directory-listing request, not any file transfers. Multiple downloads can run at once; two active downloads cannot use the same destination. The token must grant permission to view/download the build's artifacts; redirected downloads are not followed.

### Background downloads

Open **Downloads...** from the main window (Ctrl+J), the tray menu, or the artifact browser to see the current session's downloads, including progress, status, build and destination. The main-window button shows the active count. The artifact browser's Downloads button closes that browser before opening the manager. Closing the manager does not stop downloads. Use **Cancel download** for an active transfer, **Open file** or **Show in folder** for saved files, and **Remove** or **Clear finished** to remove inactive entries from the list without deleting files. Cancelled or failed downloads remove their temporary files and preserve any pre-existing destination. The list is session-only; transfers are not resumed after exiting. Closing the application or switching to read-only mode while downloads are active requires confirmation and waits for cancellation/cleanup. Read-only mode has no download manager or artifact downloads. Kit generation still manages its own temporary artifact downloads within its wizard.

## Build monitoring (editor mode only)

After a successful Connect, the application checks all configurations and branches of the selected project every 30 seconds, regardless of the visible configuration, history size or text/release filters. The first successful poll establishes a baseline without notifying about historical builds; builds already running are monitored for completion. Subsequent polls retrieve running builds and builds finished since the previous successful poll (with an overlapping time window). The stable build ID prevents duplicate start or finish notifications when build numbers change. Very short builds that finish between checks can produce both events. Missing/deleted builds are not treated as finished. Changing project or reconnecting starts a new monitoring session; read-only mode never starts monitoring. Network failures are shown in the header and retried on subsequent polls without advancing the successful-poll cursor.

Windows toast notifications report the configuration, branch, version when available, build ID and the lifecycle result (started, succeeded, failed or cancelled). Clicking a new build toast restores the application, selects the relevant project/configuration, clears the text and release filters, and selects and scrolls to the build by its stable ID. A build outside the history limit is included until the next explicit refresh or project/configuration change. Navigation waits for an active modal dialog or request to finish. If disconnected, the app can connect using matching saved credentials, or prompts you to connect to the notification's server; credentials are never sent to a different server because of a notification. Read-only mode ignores online build activations. Tray balloon notifications also support build selection (the latest balloon). Previously delivered notifications retain their original activation behavior. Windows notification settings and Do Not Disturb determine whether toasts appear and remain in Notification Center. If native toast delivery throws an error, a tray balloon is attempted instead. Monitoring continues while minimized; the main window's Close button and tray Exit stop monitoring. The app must remain running and connected; it does not monitor while closed.

Observed builds are also published to the shared SQLite catalogue and the visible history updates without showing the foreground loading indicator. Existing cached builds are retained; finished builds are not overwritten by an older running observation. The header indicates monitoring state and the last successful check or an error. Read-only clients still use F5 to refresh from SQLite.

## Release links

A green tag icon beside the version identifies a build with one or more saved releases. Hover over the icon to see the release count. Enable **Only builds with releases** to restrict the loaded build history to those builds; this combines with the text filter and applies to JSON export as well. The checkbox defaults to enabled when starting or entering read-only mode, and disabled in editor mode. Viewers can uncheck it to browse other cached builds. Refreshing or changing the project/configuration does not reset the checkbox. The project/configuration selection limits the displayed builds. History size limits recent builds, but in read-only mode older cached builds with saved releases are also included. Icons and filtering update immediately after saving the release dialog, including when the last release is deleted. Refresh reloads release counts from SQLite. If the database cannot be read, build history remains available and the release-only filter is disabled until a successful refresh. Exported build rows include the last loaded release count (null if unavailable). Refresh (F5) also reloads changes made by colleagues.

Double-click a build, or select it and click **Release** (Alt+R). The dialog displays the build's configuration, normalized version, original build number, branch and ID. A single build can have multiple releases, each with a user-defined **Release configuration** name and its own links. Select a release in the list to edit it, use **Add** to create another, or **Delete** to remove the selected release from the draft. For each release you can independently assign:

- **Jira release**: the URL of an existing Jira release.
- **Confluence release notes**: the URL of the release notes page.
- **Kit**: the published release folder or another HTTP(S) URL, absolute Windows drive path or UNC network share path (including equivalent file URLs).
- **Local kit** (editor only): the generated local file path. **Make kit** fills this field without changing the published Kit link. **Publish** asks the installed provider to publish that file to a directory, then fills Kit with the returned folder path. Click **Save** to persist both fields. Publishing does not require a live artifact download. Closing the dialog without saving discards metadata edits, not files already generated or published.

Use **Open** to visit a web link or open a kit folder in Explorer (a kit file is selected in Explorer, not executed). Opening a link does not save it. **Save** atomically persists the entire list of releases for the selected build; **Cancel** discards all changes, including additions and deletions. The configuration name is required, but links are optional. Clearing all links keeps the named release; use **Delete** to remove it explicitly. Switching between releases preserves unsaved edits within the dialog. **Make kit** is hidden in read-only mode. In editor mode it becomes available only when the selected build has downloadable artifacts, a compatible optional kit builder is installed, and a release with a configuration name is selected. Otherwise its tooltip explains why. The dialog checks published artifact metadata (including nested folders) asynchronously without blocking release link editing or downloading artifact contents. See [Optional kit builder](#optional-kit-builder).

Release metadata is stored in SQLite. The default database is `%LOCALAPPDATA%/BadWolfTeamCity/releases.sqlite3`. Each record in `build_releases` is keyed by normalized TeamCity server URL, numeric build ID and a stable release ID. Builds with identical displayed versions and builds on different servers remain independent. All releases are restored when the same build is selected after a refresh or application restart. Existing single-release records from the earlier schema are migrated transactionally and appear as a release named **Default**, which can be renamed; their links are preserved. Back up the database before downgrading to an older application version, which does not understand the new schema. The database stores links in plain text and contains no TeamCity token. Back up or share it only in accordance with your organization's policies. The public application does not make Jira or Confluence API requests. Kit generation and filesystem publication are delegated to an optional locally installed provider. Existing databases gain local-kit and provider metadata columns transactionally in editor mode. Local paths are stored in the shared database as plain text, but excluded from read-only queries and UI; this is not a filesystem access boundary. Older read-only schemas remain supported; do not use older editors that would discard the added metadata.

## Optional kit builder

The public application contains only a versioned plugin contract and a host for the **Make kit** action. It builds and runs without any private repositories, private NuGet feeds or provider DLLs. Packaging rules, destination selection and implementation-specific UI belong to the separate provider.

- Build the provider against `BadWolfTeamCity.Kit.Abstractions.dll` (contract version 1.1.0, assembly version 1.1.0.0, supplied by BadWolfTeamCity 0.5.0 and 0.6.0; rebuild providers if their contract version differs), targeting .NET 8. The provider assembly must be named `BadWolfTeamCity.KitBuilder.dll` and contain exactly one public, non-abstract `IKitBuilder` implementation with a public parameterless constructor.
- Reference the public contract from a local checkout or a compiled contract DLL. Do not add a reference to the private provider in the public solution. For dependency resolution, use `<EnableDynamicLoading>true</EnableDynamicLoading>` in the provider project and deploy its dependency files, including its `.deps.json` if generated.
- Put the provider and its dependencies in `plugins/kit/` relative to `BadWolfTeamCity.exe`, then restart the application. This folder is ignored by Git; do not publish private binaries, source code, packaging rules or internal paths in the public repository.
- The provider receives the selected build metadata and selected release draft, an artifact service scoped to that build, an optional paged related-build service, progress reporting and cancellation. The related-build service accepts an exact configuration ID, lists finished builds across branches and provides each with its own scoped artifact service on the same authenticated server. No product-specific configuration IDs are embedded in the host. The contract does not expose the access token or the database. Artifact IDs must be obtained from the supplied service; it uses the host's authenticated download implementation. The provider may show its own UI, but must keep the dispatcher responsive, await all work, honor cancellation and own cleanup of partial outputs. No callback should be used after the operation returns.
- A successful builder returns the resulting absolute local file path and optional provider-defined publication profile/version. The host puts the path in **Local kit**. A provider implementing the optional `IKitPublisher` capability owns the destination picker, publication naming, copying and cleanup, returning the published directory in **Kit**. The host persists both paths and opaque publication metadata on Save. Returning null, cancelling or failing leaves the corresponding previous link unchanged. Editing the local path clears stale provider metadata. Publication rules and destination preferences belong exclusively to the provider.
- The provider runs in the application's process with the current user's privileges. Assembly dependency isolation is not a security sandbox. Install only trusted provider binaries from an authorized source. Read-only mode does not load the provider or query artifact availability.

The test-only fixture under `src/tests` verifies the plugin contract without containing any actual kit generation logic.

## Shared release database

Use **Database...** in the header or F10, even before connecting to TeamCity. Select **Use custom database**, enter an absolute database file path or use **Browse...**, and click **Save**. Both local paths and UNC network paths are supported. The default location creates a database automatically if needed in editable mode. A custom location must point to an existing BadWolfTeamCity database; the app never silently creates a replacement or falls back to the local database if the custom file becomes unavailable. Saving database settings does not require reconnecting to TeamCity and reloads release metadata for the currently displayed builds.

To share an existing database:

1. Close every instance using the source database. Ensure no journal or WAL files remain (do not delete journal files manually).
2. Copy the default release database to a stable, access-controlled network share, for example `\\files.example.test\Shared\releases.sqlite3`.
3. Configure that same database path in each colleague's BadWolfTeamCity settings, or distribute a preconfigured `settings.json` next to the executable. Editors enter their own TeamCity access token. Read-only viewers do not need a token or TeamCity access.
4. Give intended editors read/write permissions on the database file and permission to create/delete SQLite journal files in its containing directory. Press F5 to see colleagues' latest saved release changes.

### Offline viewing without TeamCity access

An editor publishes build metadata automatically when loading a project's history in TeamCity. Only projects actually opened in the application, their available configurations and retrieved builds are published into the selected SQLite database. Subsequent refreshes update previously seen builds and retain older ones. No token, artifact contents, logs or complete project catalog is published. Only share a database with colleagues authorized to see its build and release metadata.

Enable **Read-only (view releases without editing)** in the Database dialog for a viewer. The selected mode is saved in the portable settings file and indicated in the main window header. Read-only clients can browse releases, copy links and open them, but cannot add, modify, delete or save releases. The connection panel and TeamCity-specific actions (Open in TeamCity, Artifacts, Downloads) are hidden. The viewer automatically loads published projects, configurations and builds at startup and F5 refreshes them from SQLite, without making any TeamCity requests. The configured Server selects the cached server; if it is blank and only one server is published, that server is selected automatically. An empty catalog means an editor needs to load a project first. In the viewer, History size limits recent cached builds but older cached builds with releases are also included; existing releases whose builds have never been published need an editor to load those builds first. The status shows the last publication time of the selected project, not live TeamCity status. The SQLite connection is opened in read-only mode; the application does not create, migrate or write to the database in this mode. An editor must initialize or migrate the database first. For enforced access restrictions, give viewers read-only share and filesystem permissions as well: the local setting is not an authorization boundary and can be changed by the user.

Switching locations does not copy, merge or delete database files. Release edits remain transactional, and saving an outdated editor snapshot is rejected to avoid overwriting someone else's changes. A shared database uses rollback journaling (DELETE mode, FULL synchronous); WAL databases are rejected. SQLite relies on the filesystem's locking and flush guarantees. Sharing a SQLite file across computers is not equivalent to a client/server database and can cause corruption on unreliable network filesystems. Use a properly managed SMB share, avoid offline-file synchronization and cloud-synced folders, and arrange regular consistent backups. Do not copy/replace the live database while clients are using it. For sustained concurrent editing, prefer a client/server database instead. See [SQLite's network filesystem caveats](https://www.sqlite.org/useovernet.html).

## Portable configuration and security

Configuration is saved in `settings.json` next to `BadWolfTeamCity.exe`, not relative to the current working directory. The application folder must be writable to save changes. You can distribute the executable and a preconfigured settings file to a colleague, including the TeamCity server, preferred project and build configuration, history size, theme, database path and read-only mode. The settings file contains no access token. Read-only viewers can launch directly using a supplied settings file with `ReleaseDatabaseReadOnly` set to `true`. For example, copy the application and its prepared `settings.json` to a separate writable folder on the viewer's PC, confirm that `ReleaseDatabasePath` points to the shared database, and launch `BadWolfTeamCity.exe`. The viewer needs access to the shared database and any linked resources they intend to open, but does not need TeamCity access or the editor's credential file. A default local release database remains in `%LOCALAPPDATA%/BadWolfTeamCity/releases.sqlite3`.

If no portable settings file exists, the previous settings under `%LOCALAPPDATA%/BadWolfTeamCity/settings.json` are migrated automatically; the original is retained for rollback. An already supplied portable settings file takes precedence. Remembered credentials are stored separately in `%LOCALAPPDATA%/BadWolfTeamCity/teamcity-credential.json`, encrypted using Windows DPAPI for the current Windows user and bound to the normalized TeamCity server address. The migration preserves a previously remembered token when no private credential file exists. Unchecking Remember token on this PC clears the private token and prevents legacy token reimport. Do not distribute either credential file or the legacy settings backup.

The client uses HTTPS and the TeamCity REST API with bearer authentication. It does not bypass TLS certificate validation or follow HTTP redirects. Changing the server address clears the entered token and disconnects the current session; a new connection requires re-entering the token. No token, server URL or build history is transmitted to GitHub by the application. Exported JSON can contain internal build metadata: review it before sharing.

## Structure

```text
src/
  BadWolfTeamCity.sln
  Directory.Build.props
  BadWolfTeamCity.Core/
  BadWolfTeamCity.Kit.Abstractions/
  BadWolfTeamCity.Wpf/
  tests/
    BadWolfTeamCity.Core.Tests/
    BadWolfTeamCity.KitBuilder.TestPlugin/
```

## Build and test

```powershell
dotnet build src/BadWolfTeamCity.sln -c Release
dotnet test src/BadWolfTeamCity.sln -c Release
```

The automated tests use fake HTTP responses and temporary SQLite databases and do not require a live TeamCity server or credentials. TeamCity operations are read-only; release links are saved in the selected database. Build triggering and log download are future features. Actual kit generation requires a separately supplied provider.

See the [TeamCity REST API documentation](https://www.jetbrains.com/help/teamcity/rest/teamcity-rest-api-documentation.html).

## Branding

BadWolfTeamCity is an independent desktop client for TeamCity, not an official JetBrains product. Its executable, windows, tray icon and notification artwork use the independent BadWolfTeamCity icon. The original JetBrains TeamCity favicon is displayed only as a secondary integration identifier in the online connection header and links to the [official TeamCity website](https://www.jetbrains.com/teamcity/).

Copyright © 2026 JetBrains s.r.o. TeamCity and the TeamCity logo are trademarks of JetBrains s.r.o. The unmodified TeamCity favicon is from [JetBrains/logos](https://github.com/JetBrains/logos/blob/master/web/teamcity/favicon.ico), used in accordance with the [JetBrains Brand Guidelines](https://www.jetbrains.com/company/brand/). JetBrains does not sponsor or endorse this application.
