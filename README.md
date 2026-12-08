# LavHub

English | [Русский](README.ru.md)

**LavHub is a local application hub for the Laveyana ecosystem.** It discovers releases, installs applications and launches them from a single interface. Built with .NET 10, .NET MAUI and [Laveyana.Maui.UI](https://github.com/ivmu5/Laveyana.Maui.UI), LavHub works directly with GitHub Releases without requiring a dedicated server or account.

[License](LICENSE) · [Laveyana.Maui.UI](https://github.com/ivmu5/Laveyana.Maui.UI)

> **Development status:** early prototype (0.1.0). Windows x64 only. The build and end-to-end installation flow still require validation on Windows.

## Applications

| Application | Description | Distribution |
| --- | --- | --- |
| [LavPulse](https://github.com/ivmu5/LavPulse) | Local music player with DJ-style mixing and rhythm analysis | [Releases](https://github.com/ivmu5/LavPulse/releases) |
| [LavOSC](https://github.com/ivmu5/LavOSC) | Modular OSC receiver for Windows | [Releases](https://github.com/ivmu5/LavOSC/releases) |

## Features

- Discover compatible Windows x64 releases in the official public repositories. Stable releases are selected by default; pre-releases are optional.
- Install portable ZIP distributions on demand, with progress and cancellation.
- View installed and available versions, install or update with a rightward swipe, and launch installed applications. No automatic downgrade.
- Verify download size and SHA-256 when published; ask for explicit confirmation if a checksum is unavailable.
- Extract into a staging directory and activate the new installation only after validation. Previously installed files remain intact.
- Use a virtualized application list, directional gestures, overlay context menus, operation notifications and Windows chrome from Laveyana.Maui.UI. Swipe left to toggle persistent favorites. Official repository icons are loaded when available; missing or unsupported images use initials.

No background service, dedicated backend, account or administrator privileges are required for the portable installation flow. Individual applications may have additional prerequisites: for example, LavOSC's virtual steering and pedal modules may require a separate vJoy installation.

- Five-zone workspace with navigation on the left, application catalog in the center and selected application details on the right. Compact windows keep navigation above the catalog and open the application page directly. The application page loads the repository README (Russian preferred, English fallback) as native text with styled headings; unsupported Markdown remains literal.

- Filter the catalog by category and toggle favorites independently. The Server tab is a placeholder for future optional server integration.

## Getting started

### Requirements

- Windows x64, with a supported Windows version (project minimum: build 17763).
- .NET 10 SDK and the `maui-windows` workload.
- Visual Studio with .NET MAUI support, if using the IDE.
- Internet access to GitHub for release discovery and downloads.

### Build and run

From the repository root:

```powershell
dotnet workload install maui-windows
dotnet build LavHub.slnx -c Debug -p:Platform=x64
dotnet run --project src/LavHub -p:Platform=x64
```

In Visual Studio, open `LavHub.slnx`, select **Debug | x64**, set `LavHub` as the startup project and choose **Windows Machine** as the launch profile. If the IDE retains an obsolete configuration from an earlier prototype, close it and remove the local `.vs` directory before reopening the solution.

### Portable publish

```powershell
dotnet publish src/LavHub -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:WindowsAppSDKSelfContained=true -o artifacts/LavHub
.\artifacts\LavHub\Laveyana.LavHub.exe
```

Keep the entire published directory together when moving or distributing the application.

## Dependencies

| Dependency | Version |
| --- | --- |
| Microsoft.Maui.Controls | 10.0.120 |
| Laveyana.Maui.UI | 1.26.12.11 |
| Laveyana.Maui.UI.Windows | 1.26.12.11 |

Both Laveyana packages use the same `LaveyanaUiVersion` property in `src/LavHub/LavHub.csproj`. If the pinned version is not yet available on NuGet.org, obtain the matching packages from the library's Verify workflow and restore from a local feed:

```powershell
dotnet restore src/LavHub -p:Platform=x64 -s C:\NuGetFeed -s https://api.nuget.org/v3/index.json
```

## Architecture

```text
src/LavHub/
  MauiProgram.cs       MAUI and theme registration
  HubApplication.cs    Window lifecycle and single-instance guard
  HubPage.cs           Application catalog and operation UI
  ReleaseDecision.cs   Conservative version comparison
  AppIcons.cs          Bounded repository icon loading
  AppReadme.cs         Bounded repository README loading and text presentation
  Installer.cs         Release discovery, download and installation
  Platforms/Windows/   Windows entry point and manifest
tests/LavHub.Checks/   Standalone installer checks
.github/workflows/    Windows build and checks
```

The installer is independent of MAUI controls. Its catalog identifies official GitHub repositories and expected Windows ZIP archives. Release checks currently examine up to 100 releases per repository. The installer does not execute downloaded programs automatically.

### Local storage

```text
%LOCALAPPDATA%/Laveyana/LavHub/Applications/
  LavPulse/
    current.json
    version-<id>/
  LavOSC/
    current.json
    version-<id>/
```

`current.json` identifies the active installation. New versions use separate directories, leaving earlier versions on disk. Existing installations outside LavHub and application user data are not migrated or deliberately modified by the installer. Compatibility of application data across versions is not guaranteed.

### Download and extraction checks

LavHub checks archive size (up to 2 GiB), validates the published SHA-256 when available, rejects unsafe ZIP paths and selected unsafe entry types, limits extraction to 8 GiB and 50,000 entries, and requires a unique expected executable before activation. A checksum obtained from GitHub is not an independent publisher signature.

## Verification

Run the installer checks without MAUI or network access:

```powershell
dotnet run --project tests/LavHub.Checks -c Release
```

The Windows checks workflow is configured to run these checks, build the solution and publish a Windows x64 artifact. A successful build, live release download and installation of both applications have not yet been confirmed for this prototype. The workflow requires the pinned NuGet packages to be available.

## Current limitations and roadmap

The prototype does not yet support uninstall, automatic updates, rollback selection, external installation discovery, shortcuts, cache cleanup or platforms other than Windows x64. Old versions and temporary files left by an interrupted process may consume disk space.

Future development is expected to include application lifecycle management, a local agent, centralized diagnostics and cooperative resource coordination across applications. A modular server may be added for optional remote services. Local installation and use must remain independent of that server.

## License

LavHub's original source code, documentation and assets are available under the [LavHub Noncommercial Source License 1.0](LICENSE), Copyright (c) 2026 ivmu5.

Noncommercial use and modification are permitted. Distribution of covered works requires corresponding source availability under the same license. Commercial use requires prior written permission from the copyright holder, who retains the right to use and license the software commercially. See the full license for the governing terms. LavHub is source-available, not OSI-approved open source.

Independent dependencies and installed applications retain their own licenses. Laveyana.Maui.UI and its Windows adapter are distributed under the [MIT license](LICENSES/Laveyana.Maui.UI-MIT.txt). Preserve applicable third-party notices when distributing binaries.
