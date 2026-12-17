<#
.SYNOPSIS
    Registers the `hs` command in the user's PowerShell profile.
.DESCRIPTION
    This script installs the HS Messenger PowerShell module and registers
    the `hs` command persistently so it's available in all future PowerShell sessions.
.PARAMETER Force
    Overwrite existing registration.
.PARAMETER InstallModule
    Also install the module to a system-wide location (requires admin).
.NOTES
    Run once after cloning the repository to enable the `hs` command.
#>

param(
    [switch]$Force,
    [switch]$InstallModule
)

$ErrorActionPreference = "Stop"

Write-Host "╔══════════════════════════════════════╗" -ForegroundColor Cyan
Write-Host "║   HS Messenger Command Registration  ║" -ForegroundColor Cyan
Write-Host "╚══════════════════════════════════════╝" -ForegroundColor Cyan

# Check PowerShell version
if ($PSVersionTable.PSVersion.Major -lt 7) {
    Write-Error "PowerShell 7+ is required. Current version: $($PSVersionTable.PSVersion)"
    Write-Host "Install from: https://github.com/PowerShell/PowerShell/releases" -ForegroundColor Yellow
    exit 1
}

$moduleSource = Join-Path $PSScriptRoot "hs-command\hs.psm1"
$installerSource = Join-Path $PSScriptRoot "hs-command\Install-HSMessenger.ps1"

if (-not (Test-Path $moduleSource)) {
    Write-Error "Module not found at $moduleSource"
    Write-Host "Run this script from the HSMessenger/scripts directory" -ForegroundColor Yellow
    exit 1
}

if ($InstallModule) {
    # Install to system module path (requires admin)
    $moduleDest = Join-Path $env:ProgramFiles "PowerShell\Modules\HSMessenger"
    if (-not (Test-Path $moduleDest)) {
        New-Item -ItemType Directory -Path $moduleDest -Force | Out-Null
    }
    Copy-Item -Path $moduleSource -Destination (Join-Path $moduleDest "hs.psm1") -Force
    Copy-Item -Path $installerSource -Destination (Join-Path $moduleDest "Install-HSMessenger.ps1") -Force
    Write-Host "✓ Module installed to $moduleDest" -ForegroundColor Green
} else {
    # Install to user module path
    $moduleDest = Join-Path $env:USERPROFILE "Documents\PowerShell\Modules\HSMessenger"
    if (-not (Test-Path $moduleDest)) {
        New-Item -ItemType Directory -Path $moduleDest -Force | Out-Null
    }
    Copy-Item -Path $moduleSource -Destination (Join-Path $moduleDest "hs.psm1") -Force
    Copy-Item -Path $installerSource -Destination (Join-Path $moduleDest "Install-HSMessenger.ps1") -Force
    Write-Host "✓ Module installed to $moduleDest" -ForegroundColor Green
}

# Register in profile
$profilePath = $PROFILE.CurrentUserAllHosts
$importLine = "Import-Module HSMessenger"

if (-not (Test-Path $profilePath)) {
    $profileDir = Split-Path $profilePath -Parent
    if (-not (Test-Path $profileDir)) {
        New-Item -ItemType Directory -Path $profileDir -Force | Out-Null
    }
    New-Item -ItemType File -Path $profilePath -Force | Out-Null
}

$profileContent = Get-Content $profilePath -Raw -ErrorAction SilentlyContinue

if ($profileContent -like "*Import-Module*HSMessenger*") {
    if (-not $Force) {
        Write-Host "✓ Already registered in PowerShell profile" -ForegroundColor Yellow
    } else {
        $profileContent = $profileContent -replace "(?m)^.*Import-Module.*HSMessenger.*$", ""
        $profileContent = $profileContent.TrimEnd() + "`n`n# HS Messenger`n$importLine`n"
        Set-Content -Path $profilePath -Value $profileContent -Encoding UTF8
        Write-Host "✓ Re-registered in PowerShell profile" -ForegroundColor Green
    }
} else {
    $newContent = $profileContent.TrimEnd() + "`n`n# HS Messenger`n$importLine`n"
    Set-Content -Path $profilePath -Value $newContent -Encoding UTF8
    Write-Host "✓ Registered in PowerShell profile" -ForegroundColor Green
}

Write-Host "`n📋 Next steps:" -ForegroundColor Cyan
Write-Host "  1. Restart PowerShell or run: . `$PROFILE" -ForegroundColor Gray
Write-Host "  2. Test with: hs version" -ForegroundColor Gray
Write-Host "  3. Install & launch: hs go" -ForegroundColor Gray
Write-Host "`nAvailable commands:" -ForegroundColor Cyan
Write-Host "  hs go         - Install or launch HS Messenger" -ForegroundColor Gray
Write-Host "  hs update     - Update to latest version" -ForegroundColor Gray
Write-Host "  hs status     - Show network and identity status" -ForegroundColor Gray
Write-Host "  hs uninstall  - Remove HS Messenger" -ForegroundColor Gray
Write-Host "  hs version    - Show installed version" -ForegroundColor Gray