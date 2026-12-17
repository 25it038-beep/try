<#
.SYNOPSIS
    Registers the `hs` command in the user's PowerShell 7 profile.
.DESCRIPTION
    Installs the HS Messenger PowerShell module (HSMessenger.psd1 + hs.psm1)
    and registers `Import-Module HSMessenger` in $PROFILE.CurrentUserAllHosts
    so `hs go`, `hs update`, `hs status`, and `hs uninstall` persist across sessions.
#>

[CmdletBinding()]
param(
    [switch]$Force,
    [switch]$InstallModule
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Write-Host "╔══════════════════════════════════════╗" -ForegroundColor Cyan
Write-Host "║   HS Messenger Command Registration  ║" -ForegroundColor Cyan
Write-Host "╚══════════════════════════════════════╝" -ForegroundColor Cyan

if ($PSVersionTable.PSVersion.Major -lt 7) {
    Write-Error "PowerShell 7+ is required. Current version: $($PSVersionTable.PSVersion). Install PowerShell 7 from https://aka.ms/powershell"
    return
}

$moduleSource = Join-Path $PSScriptRoot "hs-command\hs.psm1"
$manifestSource = Join-Path $PSScriptRoot "hs-command\HSMessenger.psd1"
$installerSource = Join-Path $PSScriptRoot "hs-command\Install-HSMessenger.ps1"

if (-not (Test-Path $moduleSource) -or -not (Test-Path $manifestSource)) {
    Write-Error "Module files not found in $(Join-Path $PSScriptRoot 'hs-command')"
    return
}

if ($InstallModule) {
    $moduleDest = Join-Path $env:ProgramFiles "PowerShell\Modules\HSMessenger"
} else {
    $moduleDest = Join-Path $env:USERPROFILE "Documents\PowerShell\Modules\HSMessenger"
}

if (-not (Test-Path $moduleDest)) {
    New-Item -ItemType Directory -Path $moduleDest -Force | Out-Null
}

Copy-Item -Path $moduleSource -Destination (Join-Path $moduleDest "hs.psm1") -Force
Copy-Item -Path $manifestSource -Destination (Join-Path $moduleDest "HSMessenger.psd1") -Force
if (Test-Path $installerSource) {
    Copy-Item -Path $installerSource -Destination (Join-Path $moduleDest "Install-HSMessenger.ps1") -Force
}
Write-Host "✓ Module installed to $moduleDest" -ForegroundColor Green

$userModulesRoot = (Join-Path $env:USERPROFILE "Documents\PowerShell\Modules").TrimEnd('\', '/')
if (-not $InstallModule) {
    $sep = [System.IO.Path]::PathSeparator
    $entries = @($env:PSModulePath -split [regex]::Escape($sep) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if (($entries | Where-Object { $_.TrimEnd('\', '/') -ieq $userModulesRoot }).Count -eq 0) {
        $env:PSModulePath = "$userModulesRoot$sep$($env:PSModulePath)"
        $userPersisted = [Environment]::GetEnvironmentVariable('PSModulePath', 'User')
        $userEntries = if ([string]::IsNullOrWhiteSpace($userPersisted)) { @() } else { @($userPersisted -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }) }
        if (($userEntries | Where-Object { $_.TrimEnd('\', '/') -ieq $userModulesRoot }).Count -eq 0) {
            $newVal = if ($userEntries.Count -eq 0) { $userModulesRoot } else { "$userModulesRoot;$($userEntries -join ';')" }
            [Environment]::SetEnvironmentVariable('PSModulePath', $newVal, 'User')
        }
        Write-Host "✓ Added '$userModulesRoot' to PSModulePath" -ForegroundColor Green
    }
}

Import-Module (Join-Path $moduleDest "HSMessenger.psd1") -Force -Global
Register-HSCommand -Force:$Force

Write-Host "`n📋 Next steps:" -ForegroundColor Cyan
Write-Host "  1. Open a new PowerShell 7 terminal (or run: . `$PROFILE.CurrentUserAllHosts)" -ForegroundColor Gray
Write-Host "  2. Install & launch: hs go" -ForegroundColor Gray
Write-Host "`nAvailable commands:" -ForegroundColor Cyan
Write-Host "  hs            - Show command usage" -ForegroundColor Gray
Write-Host "  hs go         - Install if needed and launch HS Messenger" -ForegroundColor Gray
Write-Host "  hs update     - Check for and install the latest verified release" -ForegroundColor Gray
Write-Host "  hs repair     - Verify and repair binary, config, module, and shortcuts" -ForegroundColor Gray
Write-Host "  hs status     - Show installation, version, and backend connectivity" -ForegroundColor Gray
Write-Host "  hs uninstall  - Safely uninstall HS Messenger" -ForegroundColor Gray