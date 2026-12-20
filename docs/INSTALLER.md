# Building the Windows installer

Produces `dist\PrintService-Setup-<version>.exe` for Windows 10/11 (x64).

## Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Inno Setup 6](https://jrsoftware.org/inno-setup/downloads) (compiler `ISCC.exe`)

## One-step build

From the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build-installer.ps1
```

This will:

1. Publish a self-contained `win-x64` app to `dist\publish`
2. Compile the Inno Setup script in `installer\PrintService.iss`
3. Write the setup EXE to `dist\`
4. Also create a portable zip: `dist\PrintService-portable-<version>.zip`

### Options

```powershell
# Custom version (overrides csproj Version)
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
- Start Menu shortcut
- Optional launch at end of setup
- Uninstall entry in Apps & features
- Does **not** remove `%AppData%\PrintService` user data on uninstall

Chromium for HTML rendering is still downloaded on the first print job (Playwright), not bundled in the setup EXE.
