<#
.SYNOPSIS
    HS Messenger Standalone Installer
.DESCRIPTION
    Downloads, verifies, and installs HS Messenger in one command.
    Run: irm https://hsmessenger-backend.onrender.com/install.ps1 | iex
.NOTES
    This script is hosted on the Render backend and served at /install.ps1
#>

#Requires -Version 7
Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# Configuration
$RenderBaseUrl = "https://hsmessenger-backend.onrender.com"
$InstallRoot = "$env:LOCALAPPDATA\HSMessenger"
$ConfigDir = "$env:APPDATA\HSMessenger"
$PackageCache = "$InstallRoot\packages"
$AppExe = "$InstallRoot\HSMessenger.exe"

function Write-Status {
    param([string]$Message, [ConsoleColor]$Color = 'Cyan')
    Write-Host "`n$Message" -ForegroundColor $Color
}

function Write-Step {
    param([string]$Message)
    Write-Host "  $Message" -ForegroundColor Gray
}

function Write-Success {
    param([string]$Message)
    Write-Host "  ✓ $Message" -ForegroundColor Green
}

function Write-ErrorMsg {
    param([string]$Message)
    Write-Host "  ✗ $Message" -ForegroundColor Red
}

function Download-FileWithProgress {
    param(
        [string]$Url,
        [string]$OutputPath,
        [string]$ExpectedSha256,
        [int]$MaxRetries = 3
    )

    for ($attempt = 1; $attempt -le $MaxRetries; $attempt++) {
        try {
            Write-Step "Downloading... (attempt $attempt/$MaxRetries)"

            $webClient = New-Object System.Net.WebClient
            $webClient.Headers.Add("User-Agent", "HS-Messenger-Installer/1.0")

            # Create parent directory
            $parent = Split-Path $OutputPath -Parent
            if (-not (Test-Path $parent)) {
                New-Item -ItemType Directory -Path $parent -Force | Out-Null
            }

            $task = $webClient.DownloadFileTaskAsync($Url, $OutputPath)

            while (-not $task.IsCompleted) {
                if ($webClient.ResponseHeaders["Content-Length"]) {
                    $total = [long]$webClient.ResponseHeaders["Content-Length"]
                    $current = if (Test-Path $OutputPath) { (Get-Item $OutputPath).Length } else { 0 }
                    if ($total -gt 0) {
                        $pct = [int]($current * 100 / $total)
                        Write-Progress -Activity "Downloading HS Messenger" -Status "$([math]::Round($current/1MB,1)) / $([math]::Round($total/1MB,1)) MB" -PercentComplete $pct
                    }
                }
                Start-Sleep -Milliseconds 200
            }

            $task.Wait()
            Write-Progress -Activity "Downloading HS Messenger" -Completed

            # Verify checksum
            if ($ExpectedSha256) {
                Write-Step "Verifying SHA-256..."
                $actual = (Get-FileHash -Path $OutputPath -Algorithm SHA256).Hash
                if ($actual -ne $ExpectedSha256) {
                    throw "Checksum mismatch: expected $ExpectedSha256, got $actual"
                }
            }

            return $true
        }
        catch {
            Write-Warning "Attempt $attempt failed: $($_.Exception.Message)"
            if (Test-Path $OutputPath) { Remove-Item $OutputPath -Force -ErrorAction SilentlyContinue }
            if ($attempt -eq $MaxRetries) { throw }
            Start-Sleep -Seconds 2
        }
    }
    return $false
}

function Get-LatestRelease {
    param([string]$ApiUrl)

    Write-Step "Fetching release info from $ApiUrl..."
    try {
        $response = Invoke-RestMethod -Uri "$ApiUrl/api/releases/latest" -Method GET -TimeoutSec 30 -Headers @{ "User-Agent" = "HS-Messenger-Installer/1.0" }
        return $response
    }
    catch {
        throw "Failed to fetch release info: $($_.Exception.Message)"
    }
}

function Install-Application {
    param(
        [string]$PackagePath,
        [switch]$Force
    )

    if (Test-Path $AppExe -and -not $Force) {
        $ver = (Get-Item $AppExe).VersionInfo.FileVersion
        Write-Status "Already installed: v$ver" Yellow
        return $true
    }

    Write-Status "Installing to $InstallRoot..."

    # Extract
    Write-Step "Extracting package..."
    if (Test-Path $InstallRoot) {
        Remove-Item $InstallRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
    New-Item -ItemType Directory -Path $InstallRoot -Force | Out-Null
    Expand-Archive -Path $PackagePath -DestinationPath $InstallRoot -Force

    # Verify
    if (-not (Test-Path $AppExe)) {
        throw "HSMessenger.exe not found after extraction"
    }

    # Config directory
    if (-not (Test-Path $ConfigDir)) {
        New-Item -ItemType Directory -Path $ConfigDir -Force | Out-Null
    }

    # Default config
    $configFile = Join-Path $ConfigDir "config.json"
    if (-not (Test-Path $configFile)) {
        @{
            renderServerUrl = $RenderBaseUrl
            autoConnectRender = $true
            preferLocalNetwork = $true
            localPort = 0
            discoveryPort = 54321
            firstRun = $true
            installedAt = (Get-Date).ToString("o")
        } | ConvertTo-Json -Depth 3 | Set-Content -Path $configFile -Encoding UTF8
    }

    # Shortcuts
    Write-Step "Creating shortcuts..."
    $shell = New-Object -ComObject WScript.Shell
    $startMenu = [Environment]::GetFolderPath('StartMenu')
    $programs = Join-Path $startMenu "Programs\HS Messenger"
    $desktop = [Environment]::GetFolderPath('Desktop')

    if (-not (Test-Path $programs)) { New-Item -ItemType Directory -Path $programs -Force | Out-Null }

    foreach ($location in @($programs, $desktop)) {
        $shortcut = $shell.CreateShortcut(Join-Path $location "HS Messenger.lnk")
        $shortcut.TargetPath = $AppExe
        $shortcut.WorkingDirectory = $InstallRoot
        $shortcut.Description = "HS Messenger - Secure Dual-Network Messaging"
        $shortcut.IconLocation = "$AppExe, 0"
        $shortcut.Save()
    }

    Write-Success "Installation complete"
    return $true
}

function Launch-Application {
    param([switch]$Wait)

    Write-Status "Launching HS Messenger..." Cyan
    $process = Start-Process -FilePath $AppExe -WorkingDirectory $InstallRoot -PassThru
    if ($Wait) { $process.WaitForExit() }
    else { Write-Success "Launched (PID: $($process.Id))" }
}

# ==================== MAIN ====================
try {
    Write-Host "`n╔══════════════════════════════════════╗" -ForegroundColor Cyan
    Write-Host "║     HS Messenger Installer v1.0      ║" -ForegroundColor Cyan
    Write-Host "║   Secure Dual-Network Messaging      ║" -ForegroundColor Cyan
    Write-Host "╚══════════════════════════════════════╝" -ForegroundColor Cyan

    # Check PowerShell version
    if ($PSVersionTable.PSVersion.Major -lt 7) {
        throw "PowerShell 7+ required. Current: $($PSVersionTable.PSVersion)"
    }

    # Fetch release
    $release = Get-LatestRelease $RenderBaseUrl
    Write-Step "Version: $($release.version) ($([math]::Round($release.sizeBytes/1MB,1)) MB)"

    # Download
    $packagePath = Join-Path $PackageCache "HSMessenger-$($release.version).zip"
    Download-FileWithProgress -Url $release.downloadUrl -OutputPath $packagePath -ExpectedSha256 $release.sha256

    # Install
    Install-Application -PackagePath $packagePath

    # Launch
    Launch-Application

    Write-Host "`n╔══════════════════════════════════════╗" -ForegroundColor Green
    Write-Host "║   Installation Complete! 🎉          ║" -ForegroundColor Green
    Write-Host "╚══════════════════════════════════════╝" -ForegroundColor Green
    Write-Host "`nNext time, just run: hs go" -ForegroundColor Gray
}
catch {
    Write-Host "`n╔══════════════════════════════════════╗" -ForegroundColor Red
    Write-Host "║   Installation Failed                ║" -ForegroundColor Red
    Write-Host "╚══════════════════════════════════════╝" -ForegroundColor Red
    Write-ErrorMsg $_.Exception.Message
    exit 1
}