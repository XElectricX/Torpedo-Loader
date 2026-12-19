<#
.SYNOPSIS
    Enables or disables Ahwoo Launcher shim mode (renaming Torpedia.exe <-> Torpedia.orig.exe
    and placing TorpediaModded.exe as Torpedia.exe so launching from Ahwoo loads mods automatically).
.PARAMETER GameDir
    Target Torpedia game installation directory (defaults to .\Torpedia).
.PARAMETER Mode
    'Enable', 'Disable', or 'Status'.
#>
param(
    [ValidateSet("Enable", "Disable", "Status")]
    [string]$Mode = "Status",
    [string]$GameDir = ".\Torpedia"
)

$ErrorActionPreference = "Stop"
$ResolvedGameDir = (Resolve-Path $GameDir).Path
$MainExe = Join-Path $ResolvedGameDir "Torpedia.exe"
$OrigExe = Join-Path $ResolvedGameDir "Torpedia.orig.exe"
$ModdedExe = Join-Path $ResolvedGameDir "TorpediaModded.exe"

$IsEnabled = Test-Path $OrigExe

if ($Mode -eq "Status") {
    if ($IsEnabled) {
        Write-Host "Ahwoo Shim Mode: ENABLED (Torpedia.exe is launcher shim; original binary is Torpedia.orig.exe)"
    } else {
        Write-Host "Ahwoo Shim Mode: DISABLED (Torpedia.exe is untouched vanilla binary; use TorpediaModded.exe to launch modded)"
    }
    return
}

if ($Mode -eq "Enable") {
    if ($IsEnabled) {
        Write-Host "Ahwoo Shim Mode is already enabled."
        return
    }
    if (-not (Test-Path $ModdedExe)) {
        throw "TorpediaModded.exe not found in '$ResolvedGameDir'. Run tools\build_and_deploy.ps1 first."
    }
    if (-not (Test-Path $MainExe)) {
        throw "Torpedia.exe not found in '$ResolvedGameDir'."
    }
    Move-Item -Path $MainExe -Destination $OrigExe
    Copy-Item -Path $ModdedExe -Destination $MainExe -Force
    Write-Host "Ahwoo Shim Mode ENABLED: Torpedia.exe -> Torpedia.orig.exe, shim installed as Torpedia.exe."
}
elseif ($Mode -eq "Disable") {
    if (-not $IsEnabled) {
        Write-Host "Ahwoo Shim Mode is already disabled."
        return
    }
    if (Test-Path $MainExe) {
        Remove-Item -Path $MainExe -Force
    }
    Move-Item -Path $OrigExe -Destination $MainExe
    Write-Host "Ahwoo Shim Mode DISABLED: Restored original Torpedia.exe."
}
