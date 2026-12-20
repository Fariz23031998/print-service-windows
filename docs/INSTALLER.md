# Building the Windows installer

Produces `dist\PrintService-Setup-<version>.exe` for Windows 10/11 (x64).

## Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Inno Setup 6](https://jrsoftware.org/inno-setup/downloads) (compiler `ISCC.exe`)
- Microsoft Edge (included with Windows 10/11) or Google Chrome, used headless to print the user guide to PDF

## One-step build

From the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build-installer.ps1
```

This will:

1. Publish a self-contained `win-x64` app to `dist\publish`
2. Convert `docs\USER_GUIDE.md` to `dist\publish\docs\UserGuide.pdf` with `src\PrintService.DocsBuilder` (Markdown to HTML, then headless Edge prints the PDF). The build fails if the PDF is not produced.
3. Compile the Inno Setup script in `installer\PrintService.iss`
4. Write the setup EXE to `dist\`
5. Also create a portable zip: `dist\PrintService-portable-<version>.zip`

To regenerate only the PDF:

```powershell
dotnet run --project src\PrintService.DocsBuilder -c Release -- docs\USER_GUIDE.md dist\UserGuide.pdf 1.1.0
```

## Versioning

The version lives in one place: `<Version>` in `Directory.Build.props` at the repository root. Bump it there for each release (SemVer `MAJOR.MINOR.PATCH`). The build script stamps it, together with the short git commit, into every assembly, the setup EXE name, and the Apps & features entry.

At runtime the agent:

- Shows the version in the tray tooltip, the tray menu, and the status window title (for example `1.1.0 (6a058ea)`)
- Logs the version on each start, and logs `Updated from X to Y` / `Downgraded from X to Y` after an install changes it
- Keeps version history in `%AppData%\PrintService\version.json`
- Reports `agentVersion` to the server in `auth` and `printers` messages (see [PROTOCOL.md](../PROTOCOL.md))

Setup detects an existing installation: it shows the installed and new version on the welcome page and asks for confirmation before downgrading (silent installs proceed).

### Options

```powershell
# Custom version (overrides Directory.Build.props)
.\scripts\build-installer.ps1 -Version 1.2.0

# Framework-dependent publish (smaller; requires .NET 8 Desktop Runtime on target PCs)
.\scripts\build-installer.ps1 -SelfContained:$false

# Skip Inno if you only need the published folder / zip
.\scripts\build-installer.ps1 -SkipInno
```

## Manual steps

```bat
dotnet publish src\PrintService\PrintService.csproj -c Release -r win-x64 --self-contained true -o dist\publish ^
  /p:PublishSingleFile=false /p:IncludeNativeLibrariesForSelfExtract=true

"C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\PrintService.iss
```

## What the installer does

- Installs per-user under `%LocalAppData%\Programs\PrintService` (no admin required by default)
- Start Menu shortcuts for the app and the PDF user guide
- Desktop shortcut (checked by default; users can untick it)
- Optional launch at end of setup
- Uninstall entry in Apps & features
- Does **not** remove `%AppData%\PrintService` user data on uninstall

Chromium for HTML rendering is still downloaded on the first print job (Playwright), not bundled in the setup EXE.
