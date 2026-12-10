# BadWolfTeamCity

A Windows desktop client for TeamCity. Connect to a TeamCity server from your own network, browse accessible projects and build configurations, inspect recent builds from all branches, open build pages, download build artifacts, associate release links with builds, and export the displayed build history.

## Requirements

- Windows 10 or 11
- .NET 8 SDK and Visual Studio 2022 with the .NET desktop development workload
- Network access to your TeamCity server (including a VPN if required)
- A TeamCity access token with permission to view the projects and builds you need

## Getting started

1. Open `src/BadWolfTeamCity.sln` in Visual Studio.
2. Run `BadWolfTeamCity.Wpf`.
3. Enter the HTTPS base URL of your TeamCity server (including its context path, if applicable).
4. Create an access token in TeamCity under **My Settings & Tools → Access Tokens** and enter it in the password field.
5. Optionally select **Remember token on this PC**, then click **Connect**.
6. Select a project and build configuration (or all configurations). Choose the history size and use the filter to narrow the results.

After connecting, the connection settings collapse automatically. Use **Connection...** in the header to reopen them. The header's **Dark / Light** switch changes the appearance of both the main window and artifact browser; the selected theme is remembered between launches, even before connecting. Minimizing the main window hides it in the Windows notification area. Double-click the tray icon or select **Open** from its context menu to restore the previous window state. Select **Exit** in the tray menu or close the main window to quit.

F5 refreshes the build history; F3 focuses its filter. Alt+O (**Open in TeamCity**) opens the selected build in your browser, Alt+A opens its artifacts, Alt+R edits its release links, and Alt+E exports the visible build history. Double-click a build to open its Release dialog. **Export JSON** saves the currently displayed rows, including their build numbers and revisions when available. The Version column and exported Version field use the final segment after # (or the full number when # is absent). Branch-labelled versions in the form `major.minor.patch-branch.counter` are normalized to `major.minor.patch.counter`, e.g. `1.2.3-release.45` becomes `1.2.3.45`. Other version formats remain intact. The original Build number and Branch are preserved, and the filter also matches the normalized version. These are not independently verified assembly versions.

Select a build and click **Artifacts...** to browse the published files. Open folders with **Browse** or by double-clicking; use **Back** to return. Select a file and click **Download...** to choose its destination. Archives are downloaded as published, without automatic extraction. Downloads stream directly to a temporary file next to the destination and are moved into place only after successful completion. Use **Cancel** to stop a download. The token must grant permission to view/download the build's artifacts; redirected downloads are not followed.

## Release links

A green tag icon beside the version identifies a build with one or more locally saved releases. Hover over the icon to see the release count. Enable **Only builds with releases** to restrict the loaded build history to those builds; this combines with the text filter and applies to JSON export as well. The history size and project/configuration selection still limit the loaded builds. Icons and filtering update immediately after saving the release dialog, including when the last release is deleted. Refresh reloads release counts from SQLite. If the database cannot be read, build history remains available and the release-only filter is disabled until a successful refresh. Exported build rows include the locally known release count (null if unavailable).

Double-click a build, or select it and click **Release** (Alt+R). The dialog displays the build's configuration, normalized version, original build number, branch and ID. A single build can have multiple releases, each with a user-defined **Release configuration** name and its own links. Select a release in the list to edit it, use **Add** to create another, or **Delete** to remove the selected release from the draft. For each release you can independently assign:

- **Jira release**: the URL of an existing Jira release.
- **Confluence release notes**: the URL of the release notes page.
- **Kit**: an HTTP(S) URL, absolute Windows drive path or UNC network share path (including equivalent file URLs).

Use **Open** to visit a web link or open a kit folder in Explorer (a kit file is selected in Explorer, not executed). Opening a link does not save it. **Save** atomically persists the entire list of releases for the selected build; **Cancel** discards all changes, including additions and deletions. The configuration name is required, but links are optional. Clearing all links keeps the named release; use **Delete** to remove it explicitly. Switching between releases preserves unsaved edits within the dialog. **Make kit** is visible but disabled until kit generation is implemented.

Release metadata is stored locally in `%LOCALAPPDATA%/BadWolfTeamCity/releases.sqlite3`, using SQLite. Each record in `build_releases` is keyed by normalized TeamCity server URL, numeric build ID and a stable release ID. Builds with identical displayed versions and builds on different servers remain independent. All releases are restored when the same build is selected after a refresh or application restart. Existing single-release records from the earlier schema are migrated transactionally and appear as a release named **Default**, which can be renamed; their links are preserved. Back up the database before downgrading to an older application version, which does not understand the new schema. The database stores links in plain text and contains no TeamCity token. Back up or share it only in accordance with your organization's policies. No Jira or Confluence API requests, release changes, uploads or kit creation are performed.

## Connection and security

The client uses HTTPS and the TeamCity REST API with bearer authentication. It does not bypass TLS certificate validation or follow HTTP redirects. Settings are stored under `%LOCALAPPDATA%/BadWolfTeamCity`; optional token storage uses Windows DPAPI for the current Windows user. Changing the server address clears the entered token and disconnects the current session; a new connection requires re-entering the token. No token, server URL or build history is transmitted to GitHub by the application. Exported JSON can contain internal build metadata: review it before sharing.

## Structure

```text
src/
  BadWolfTeamCity.sln
  Directory.Build.props
  BadWolfTeamCity.Core/
  BadWolfTeamCity.Wpf/
  tests/
    BadWolfTeamCity.Core.Tests/
```

## Build and test

```powershell
dotnet build src/BadWolfTeamCity.sln -c Release
dotnet test src/BadWolfTeamCity.sln -c Release
```

The automated tests use fake HTTP responses and temporary SQLite databases and do not require a live TeamCity server or credentials. TeamCity operations are read-only; release links are saved locally. Build triggering, log download, kit generation, and background monitoring are future features.

See the [TeamCity REST API documentation](https://www.jetbrains.com/help/teamcity/rest/teamcity-rest-api-documentation.html).
