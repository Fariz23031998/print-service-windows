#Requires -Version 5.1
<#
.SYNOPSIS
  Publishes Print Service and builds a Windows 10/11 installer (Inno Setup).

.EXAMPLE
  .\scripts\build-installer.ps1
  .\scripts\build-installer.ps1 -Version 1.2.0
  .\scripts\build-installer.ps1 -SelfContained:$false
#>
[CmdletBinding()]
param(
    [string] $Version = "",
    [bool] $SelfContained = $true,
    [switch] $SkipInno,
    [ValidateSet("win-x64")]
    [string] $Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"

function Find-DotNet {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    $candidates = @()
    if ($cmd) { $candidates += $cmd.Source }
    $candidates += @(
        "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe",
        "$env:ProgramFiles\dotnet\dotnet.exe",
        "${env:ProgramFiles(x86)}\dotnet\dotnet.exe"
    )
    $found = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $found) {
        throw "dotnet SDK not found. Install .NET 8 SDK from https://dotnet.microsoft.com/download"
    }
    return $found
}

function Find-ISCC {
    $cmd = Get-Command ISCC -ErrorAction SilentlyContinue
    $candidates = @()
    if ($cmd) { $candidates += $cmd.Source }
    $candidates += @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 7\ISCC.exe"
    )
    return $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
}

function Get-ProjectVersion([string] $propsFile) {
    [xml] $xml = Get-Content -LiteralPath $propsFile
    $node = $xml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1
    if (-not $node) { throw "No <Version> found in $propsFile" }
    return ([string] $node).Trim()
}

function Get-GitCommit([string] $repoRoot) {
    $git = Get-Command git -ErrorAction SilentlyContinue
    if (-not $git) { return $null }
    $commit = & git -C $repoRoot rev-parse --short HEAD 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $commit) { return $null }
    & git -C $repoRoot diff --quiet HEAD -- src 2>$null
    if ($LASTEXITCODE -ne 0) { $commit = "$commit-dirty" }
    return ([string] $commit).Trim()
}

$root = Resolve-Path (Join-Path $PSScriptRoot "..")
$csproj = Join-Path $root "src\PrintService\PrintService.csproj"
$versionProps = Join-Path $root "Directory.Build.props"
$publishDir = Join-Path $root "dist\publish"
$distDir = Join-Path $root "dist"
$iss = Join-Path $root "installer\PrintService.iss"

if (-not $Version) {
    $Version = Get-ProjectVersion $versionProps
}
if ($Version -notmatch '^(\d+)\.(\d+)\.(\d+)(-[0-9A-Za-z.-]+)?$') {
    throw "Version '$Version' is not SemVer (expected MAJOR.MINOR.PATCH or MAJOR.MINOR.PATCH-suffix)."
}
# Windows file/installer version resources must be purely numeric.
$numericVersion = "$($Matches[1]).$($Matches[2]).$($Matches[3]).0"
$commit = Get-GitCommit $root

$dotnet = Find-DotNet
Write-Host "Using dotnet: $dotnet"
Write-Host "Version: $Version  Commit: $(if ($commit) { $commit } else { 'unknown' })"
Write-Host "Runtime: $Runtime  SelfContained: $SelfContained"

if (Test-Path $publishDir) {
    Remove-Item -LiteralPath $publishDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $publishDir, $distDir | Out-Null

$publishArgs = @(
    "publish", $csproj,
    "-c", "Release",
    "-r", $Runtime,
    "--self-contained", ($(if ($SelfContained) { "true" } else { "false" })),
    "-o", $publishDir,
    "/p:Version=$Version",
    "/p:FileVersion=$numericVersion",
    "/p:PublishSingleFile=false",
    "/p:DebugType=None",
    "/p:DebugSymbols=false"
)
if ($commit) { $publishArgs += "/p:SourceRevisionId=$commit" }

Write-Host "`n=== Publishing ==="
& $dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# Bundle user docs into the app folder for the Start Menu shortcut and the tray "User guide" item
$docsDest = Join-Path $publishDir "docs"
New-Item -ItemType Directory -Force -Path $docsDest | Out-Null
Copy-Item (Join-Path $root "PROTOCOL.md") (Join-Path $docsDest "PROTOCOL.md") -Force -ErrorAction SilentlyContinue

Write-Host "`n=== User guide PDF ==="
$userGuidePdf = Join-Path $docsDest "UserGuide.pdf"
& $dotnet run --project (Join-Path $root "src\PrintService.DocsBuilder\PrintService.DocsBuilder.csproj") -c Release -- `
    (Join-Path $root "docs\USER_GUIDE.md") $userGuidePdf $Version
if ($LASTEXITCODE -ne 0) { throw "User guide PDF generation failed with exit code $LASTEXITCODE" }
if (-not (Test-Path $userGuidePdf)) { throw "Expected user guide PDF not found: $userGuidePdf" }

function New-PortableZip([string] $sourceDir, [string] $zipPath) {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (Test-Path $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    $attempt = 0
    while ($true) {
        $attempt++
        try {
            # CreateFromDirectory can hit transient locks (AV / indexer) right after publish.
            [System.IO.Compression.ZipFile]::CreateFromDirectory(
                $sourceDir,
                $zipPath,
                [System.IO.Compression.CompressionLevel]::Optimal,
                $false)
            return
        }
        catch {
            if ($attempt -ge 5) { throw }
            Write-Warning "Zip attempt $attempt failed ($($_.Exception.Message)); retrying..."
            Start-Sleep -Seconds (2 * $attempt)
            if (Test-Path $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
        }
    }
}

# Build the setup EXE before zipping so a zip lock does not block the installer.
$setupOut = $null
if (-not $SkipInno) {
    $iscc = Find-ISCC
    if (-not $iscc) {
        Write-Warning @"
Inno Setup compiler (ISCC.exe) was not found.
Install Inno Setup 6 from https://jrsoftware.org/inno-setup/downloads
then re-run this script.
"@
    }
    else {
        Write-Host "`n=== Inno Setup ($iscc) ==="
        $setupOut = Join-Path $distDir "PrintService-Setup-$Version.exe"
        if (Test-Path $setupOut) { Remove-Item -LiteralPath $setupOut -Force }

        & $iscc `
            "/DMyAppVersion=$Version" `
            "/DMyAppNumericVersion=$numericVersion" `
            "/DPublishDir=$publishDir" `
            "/DOutputDir=$distDir" `
            $iss
        if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

        if (-not (Test-Path $setupOut)) {
            throw "Expected installer not found: $setupOut"
        }
        Write-Host "Created $setupOut"
    }
}
else {
    Write-Host "`nSkipInno set — setup EXE not built."
}

$portableZip = Join-Path $distDir "PrintService-portable-$Version.zip"
Write-Host "`n=== Portable zip ==="
try {
    New-PortableZip -sourceDir $publishDir -zipPath $portableZip
    Write-Host "Created $portableZip"
}
catch {
    Write-Warning "Portable zip failed: $($_.Exception.Message)"
    $portableZip = $null
}

if (-not $SkipInno -and -not $setupOut) {
    exit 2
}

Write-Host "`nDone."
if ($setupOut) { Write-Host "  Installer : $setupOut" }
if ($portableZip) { Write-Host "  Portable  : $portableZip" }
Write-Host "  Publish   : $publishDir"
