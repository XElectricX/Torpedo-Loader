<#
.SYNOPSIS
    Builds Torpedo Loader (TorpediaModLoader.dll, native TorpediaModded.exe launcher,
    and single-file dist\TorpedoLoader-Installer.exe), then optionally deploys to a game folder.
.PARAMETER GameDir
    Target Torpedia game installation directory (optional; defaults to "" to build without deploying).
#>
param(
    [string]$GameDir = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot

function Find-MsvcAndSdkToolchain {
    $cl = $null
    $msvcSearchRoots = @(
        "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Tools\MSVC",
        "C:\Program Files\Microsoft Visual Studio\2022\Professional\VC\Tools\MSVC",
        "C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Tools\MSVC",
        "C:\Program Files\Microsoft Visual Studio\2022\BuildTools\VC\Tools\MSVC",
        "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Tools\MSVC"
    )

    $vswhere = "C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath 2>$null
        if (-not [string]::IsNullOrWhiteSpace($vsPath)) {
            $msvcSearchRoots = @((Join-Path $vsPath "VC\Tools\MSVC")) + $msvcSearchRoots
        }
    }

    foreach ($msvcRoot in $msvcSearchRoots) {
        if (-not (Test-Path $msvcRoot)) { continue }
        $cl = Get-ChildItem $msvcRoot -Recurse -Filter "cl.exe" -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\Hostx64\\x64\\cl\.exe$' } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($cl) { break }
    }

    if (-not $cl) {
        $cmdCl = Get-Command "cl.exe" -ErrorAction SilentlyContinue
        if ($cmdCl) {
            $cl = Get-Item $cmdCl.Source
        }
    }

    if (-not $cl) {
        throw "Could not locate x64 MSVC cl.exe. Install Visual Studio 2022 (or Build Tools) with C++ Desktop Development."
    }
    $vcVerDir = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $cl.FullName)))

    $kitsRoot = "C:\Program Files (x86)\Windows Kits\10"
    $kitLibVer = Get-ChildItem (Join-Path $kitsRoot "Lib") -Directory |
        Where-Object { Test-Path (Join-Path $_.FullName "um\x64\kernel32.lib") } |
        Sort-Object Name -Descending |
        Select-Object -First 1
    if (-not $kitLibVer) {
        throw "Could not locate Windows 10 SDK x64 libraries under '$kitsRoot'."
    }
    $kitVer = $kitLibVer.Name
    $rcPath = Join-Path $kitsRoot "bin\$kitVer\x64\rc.exe"
    if (-not (Test-Path $rcPath)) {
        throw "Could not locate Windows 10 SDK rc.exe at '$rcPath'."
    }

    return @{
        ClPath  = $cl.FullName
        RcPath  = $rcPath
        BinDir  = Split-Path -Parent $cl.FullName
        Include = @(
            (Join-Path $vcVerDir "include"),
            (Join-Path $kitsRoot "Include\$kitVer\ucrt"),
            (Join-Path $kitsRoot "Include\$kitVer\shared"),
            (Join-Path $kitsRoot "Include\$kitVer\um")
        ) -join ";"
        Lib     = @(
            (Join-Path $vcVerDir "lib\x64"),
            (Join-Path $kitsRoot "Lib\$kitVer\ucrt\x64"),
            (Join-Path $kitsRoot "Lib\$kitVer\um\x64")
        ) -join ";"
    }
}

try {
    Write-Host "[1/4] Building TorpediaModLoader.dll (Torpedo Loader)..."
    dotnet build "src\TorpediaModLoader\TorpediaModLoader.csproj" -c Release
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build failed with exit code $LASTEXITCODE"
    }

    $tc = Find-MsvcAndSdkToolchain
    $oldPath = $env:PATH
    $oldInc = $env:INCLUDE
    $oldLib = $env:LIB

    try {
        $env:PATH = "$($tc.BinDir);$oldPath"
        $env:INCLUDE = $tc.Include
        $env:LIB = $tc.Lib

        Write-Host "[2/4] Compiling native TorpediaModded.exe launcher..."
        $launcherOutDir = Join-Path $RepoRoot "src\TorpediaLauncher\bin\Release"
        New-Item -ItemType Directory -Force -Path $launcherOutDir | Out-Null
        $PublishedLauncher = Join-Path $launcherOutDir "TorpediaModded.exe"
        $LauncherObj = Join-Path $launcherOutDir "TorpediaModded.obj"

        & $tc.ClPath /nologo /O2 /W4 /WX /DUNICODE /D_UNICODE /MT "src\TorpediaLauncher\TorpediaModded.c" "/Fo$LauncherObj" "/Fe$PublishedLauncher" /link /SUBSYSTEM:WINDOWS kernel32.lib user32.lib
        if ($LASTEXITCODE -ne 0) {
            throw "cl.exe failed compiling TorpediaModded.c with exit code $LASTEXITCODE"
        }

        Write-Host "[3/4] Compiling single-file dist\TorpedoLoader-Installer.exe..."
        $installerOutDir = Join-Path $RepoRoot "src\TorpedoLoaderInstaller\bin\Release"
        New-Item -ItemType Directory -Force -Path $installerOutDir | Out-Null
        $distDir = Join-Path $RepoRoot "dist"
        New-Item -ItemType Directory -Force -Path $distDir | Out-Null

        $InstallerRes = Join-Path $installerOutDir "TorpedoLoaderInstaller.res"
        $InstallerObj = Join-Path $installerOutDir "TorpedoLoaderInstaller.obj"
        $InstallerExe = Join-Path $distDir "TorpedoLoader-Installer.exe"

        $loaderDllDir = Join-Path $RepoRoot "src\TorpediaModLoader\bin\Release\net8.0"
        $harmonyDir = Join-Path $RepoRoot "lib\net10.0"

        & $tc.RcPath /nologo /fo "$InstallerRes" /i "src\TorpedoLoaderInstaller" /i "$launcherOutDir" /i "$loaderDllDir" /i "$harmonyDir" "src\TorpedoLoaderInstaller\TorpedoLoaderInstaller.rc"
        if ($LASTEXITCODE -ne 0) {
            throw "rc.exe failed compiling TorpedoLoaderInstaller.rc with exit code $LASTEXITCODE"
        }

        & $tc.ClPath /nologo /O2 /W4 /WX /DUNICODE /D_UNICODE /MT "src\TorpedoLoaderInstaller\TorpedoLoaderInstaller.c" "$InstallerRes" "/Fo$InstallerObj" "/Fe$InstallerExe" /link /SUBSYSTEM:WINDOWS kernel32.lib user32.lib gdi32.lib comctl32.lib shell32.lib ole32.lib
        if ($LASTEXITCODE -ne 0) {
            throw "cl.exe failed compiling TorpedoLoaderInstaller.c with exit code $LASTEXITCODE"
        }

        $installerSize = [math]::Round((Get-Item $InstallerExe).Length / 1MB, 2)
        Write-Host "  Built single-file installer: $InstallerExe ($installerSize MB)"
    }
    finally {
        $env:PATH = $oldPath
        $env:INCLUDE = $oldInc
        $env:LIB = $oldLib
    }

    if (-not [string]::IsNullOrWhiteSpace($GameDir)) {
        $ResolvedGameDir = (Resolve-Path $GameDir).Path
        if (-not (Test-Path (Join-Path $ResolvedGameDir "Torpedia.exe")) -and -not (Test-Path (Join-Path $ResolvedGameDir "Torpedia.orig.exe"))) {
            throw "Could not find Torpedia.exe (or Torpedia.orig.exe) in '$ResolvedGameDir'."
        }

        Write-Host "[4/4] Deploying Torpedo Loader to '$ResolvedGameDir'..."
        $ModLoaderDir = Join-Path $ResolvedGameDir "ModLoader"
        New-Item -ItemType Directory -Force -Path $ModLoaderDir | Out-Null

        Copy-Item "src\TorpediaModLoader\bin\Release\net8.0\TorpediaModLoader.dll" (Join-Path $ModLoaderDir "TorpediaModLoader.dll") -Force
        Copy-Item "src\TorpediaModLoader\bin\Release\net8.0\0Harmony.dll" (Join-Path $ModLoaderDir "0Harmony.dll") -Force
        Copy-Item "lib\net10.0\0Harmony.LICENSE.txt" (Join-Path $ModLoaderDir "0Harmony.LICENSE.txt") -Force
        Copy-Item $PublishedLauncher (Join-Path $ResolvedGameDir "TorpediaModded.exe") -Force

        if (Test-Path (Join-Path $ResolvedGameDir "Torpedia.orig.exe")) {
            Copy-Item $PublishedLauncher (Join-Path $ResolvedGameDir "Torpedia.exe") -Force
            Write-Host "  Updated active Ahwoo Launcher integration (Torpedia.exe -> Torpedia.orig.exe)."
        }

        $BatContent = @"
@echo off
setlocal
set "DOTNET_ReadyToRun=0"
set "DOTNET_STARTUP_HOOKS=%~dp0ModLoader\TorpediaModLoader.dll"
if exist "%~dp0Torpedia.orig.exe" (
    "%~dp0Torpedia.orig.exe" %*
) else (
    "%~dp0Torpedia.exe" %*
)
"@
        Set-Content -Path (Join-Path $ResolvedGameDir "LaunchTorpediaModded.bat") -Value $BatContent -Encoding ASCII
        Write-Host "Deployment complete!"
    }
    else {
        Write-Host "[4/4] Skipping deployment (-GameDir was empty)."
    }
}
finally {
    Pop-Location
}
