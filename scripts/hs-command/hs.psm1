<#
.SYNOPSIS
    HS Messenger - PowerShell Command Module
.DESCRIPTION
    Provides the `hs` command for installing, launching, updating, and managing HS Messenger.
.NOTES
    Author: HS Messenger Team
    Version: 1.0.0
#>

# Prevent dot-sourcing issues
if ($PSVersionTable.PSVersion.Major -lt 7) {
    Write-Error "HS Messenger requires PowerShell 7+. Current version: $($PSVersionTable.PSVersion)"
    return
}

# Module configuration
$script:ModuleRoot = Split-Path $MyInvocation.MyCommand.Definition -Parent
$script:InstallRoot = "$env:LOCALAPPDATA\HSMessenger"
$script:AppExe = "$script:InstallRoot\HSMessenger.exe"
$script:ConfigDir = "$env:APPDATA\HSMessenger"
$script:PackageCache = "$script:InstallRoot\packages"
$script:RenderBaseUrl = "https://hsmessenger-backend.onrender.com"  # Will be updated after Render deploy
$script:CurrentVersion = "1.0.0"

# Import required modules
Import-Module Microsoft.PowerShell.Management
Import-Module Microsoft.PowerShell.Utility

function Get-HSInstaller {
    <#
    .SYNOPSIS
        Downloads and verifies the HS Messenger installer package.
    #>
    [CmdletBinding()]
    param(
        [string]$Version = "latest",
        [string]$OutputPath
    )

    if (-not $OutputPath) {
        $OutputPath = Join-Path $script:PackageCache "HSMessenger-$Version.zip"
    }

    # Ensure cache directory exists
    if (-not (Test-Path $script:PackageCache)) {
        New-Item -ItemType Directory -Path $script:PackageCache -Force | Out-Null
    }

    Write-Host "📦 Fetching HS Messenger package..." -ForegroundColor Cyan

    # Get latest release info from Render backend
    $releaseInfo = Invoke-HSApiRequest "GET" "/api/releases/latest"
    if (-not $releaseInfo) {
        throw "Failed to fetch release information from Render backend"
    }

    $downloadUrl = $releaseInfo.downloadUrl
    $expectedSha256 = $releaseInfo.sha256
    $version = $releaseInfo.version

    Write-Host "  Version: $version" -ForegroundColor Gray
    Write-Host "  Size: $([math]::Round($releaseInfo.sizeBytes / 1MB, 1)) MB" -ForegroundColor Gray

    # Download with progress and resume support
    $downloaded = Download-HSFile -Url $downloadUrl -OutputPath $OutputPath -ExpectedSha256 $expectedSha256
    if (-not $downloaded) {
        throw "Download failed or checksum verification failed"
    }

    return @{
        Path = $OutputPath
        Version = $version
        Sha256 = $expectedSha256
    }
}

function Download-HSFile {
    param(
        [string]$Url,
        [string]$OutputPath,
        [string]$ExpectedSha256,
        [int]$MaxRetries = 3
    )

    for ($attempt = 1; $attempt -le $MaxRetries; $attempt++) {
        try {
            Write-Host "  Downloading... (attempt $attempt/$MaxRetries)" -ForegroundColor Gray

            $progress = @{
                Activity = "Downloading HS Messenger"
                Status = "Starting..."
                PercentComplete = 0
            }

            $webClient = New-Object System.Net.WebClient
            $webClient.Headers.Add("User-Agent", "HS-Messenger-Installer/1.0")

            # Use async download with progress
            $task = $webClient.DownloadFileTaskAsync($Url, $OutputPath)

            while (-not $task.IsCompleted) {
                if ($webClient.ResponseHeaders["Content-Length"]) {
                    $total = [long]$webClient.ResponseHeaders["Content-Length"]
                    $current = (New-Object System.IO.FileInfo $OutputPath).Length
                    if ($total -gt 0) {
                        $progress.PercentComplete = [int]($current * 100 / $total)
                        $progress.Status = "$([math]::Round($current/1MB, 1)) / $([math]::Round($total/1MB, 1)) MB"
                        Write-Progress @progress
                    }
                }
                Start-Sleep -Milliseconds 200
            }

            $task.Wait()
            Write-Progress -Activity "Downloading HS Messenger" -Completed

            # Verify checksum
            if ($ExpectedSha256) {
                Write-Host "  Verifying SHA-256..." -ForegroundColor Gray
                $actualSha256 = Get-FileHash -Path $OutputPath -Algorithm SHA256 | Select-Object -ExpandProperty Hash
                if ($actualSha256 -ne $ExpectedSha256) {
                    Write-Error "Checksum mismatch! Expected: $ExpectedSha256, Got: $actualSha256"
                    Remove-Item -Path $OutputPath -Force -ErrorAction SilentlyContinue
                    if ($attempt -lt $MaxRetries) {
                        Write-Host "  Retrying..." -ForegroundColor Yellow
                        continue
                    }
                    return $false
                }
                Write-Host "  ✓ Checksum verified" -ForegroundColor Green
            }

            return $true
        }
        catch {
            Write-Warning "Download attempt $attempt failed: $($_.Exception.Message)"
            if ($attempt -eq $MaxRetries) {
                throw
            }
            Start-Sleep -Seconds 2
        }
    }
    return $false
}

function Install-HSMessenger {
    <#
    .SYNOPSIS
        Installs HS Messenger from the downloaded package.
    #>
    [CmdletBinding()]
    param(
        [string]$PackagePath,
        [switch]$Force
    )

    Write-Host "🔧 Installing HS Messenger..." -ForegroundColor Cyan

    # Check if already installed
    if (Test-Path $script:AppExe -and -not $Force) {
        $currentVersion = Get-HSInstalledVersion
        Write-Host "  Already installed: v$currentVersion" -ForegroundColor Yellow
        Write-Host "  Use -Force to reinstall or 'hs update' to update" -ForegroundColor Gray
        return $true
    }

    # Ensure install directory
    if (-not (Test-Path $script:InstallRoot)) {
        New-Item -ItemType Directory -Path $script:InstallRoot -Force | Out-Null
    }

    # Extract package
    Write-Host "  Extracting package..." -ForegroundColor Gray
    Expand-Archive -Path $PackagePath -DestinationPath $script:InstallRoot -Force

    # Verify installation
    if (-not (Test-Path $script:AppExe)) {
        throw "Installation failed: HSMessenger.exe not found after extraction"
    }

    # Create configuration directory
    if (-not (Test-Path $script:ConfigDir)) {
        New-Item -ItemType Directory -Path $script:ConfigDir -Force | Out-Null
    }

    # Create default config if not exists
    $configFile = Join-Path $script:ConfigDir "config.json"
    if (-not (Test-Path $configFile)) {
        @{
            renderServerUrl = $script:RenderBaseUrl
            autoConnectRender = $true
            preferLocalNetwork = $true
            localPort = 0
            discoveryPort = 54321
            firstRun = $true
            installedAt = (Get-Date).ToString("o")
        } | ConvertTo-Json -Depth 3 | Set-Content -Path $configFile -Encoding UTF8
    }

    # Create shortcuts
    New-HSShortcuts

    # Generate device identity if first run
    if (-not (Test-Path (Join-Path $script:ConfigDir "IdentityStore\identity.json"))) {
        Write-Host "  Generating device identity..." -ForegroundColor Gray
        Initialize-HSIdentity
    }

    Write-Host "  ✓ Installation complete" -ForegroundColor Green
    return $true
}

function Initialize-HSIdentity {
    # The WPF app will handle identity generation on first run
    # This is just a placeholder for any pre-setup needed
}

function New-HSShortcuts {
    $shell = New-Object -ComObject WScript.Shell
    $startMenu = [Environment]::GetFolderPath('StartMenu')
    $programs = Join-Path $startMenu "Programs\HS Messenger"
    $desktop = [Environment]::GetFolderPath('Desktop')

    if (-not (Test-Path $programs)) {
        New-Item -ItemType Directory -Path $programs -Force | Out-Null
    }

    # Start Menu shortcut
    $shortcut = $shell.CreateShortcut(Join-Path $programs "HS Messenger.lnk")
    $shortcut.TargetPath = $script:AppExe
    $shortcut.WorkingDirectory = $script:InstallRoot
    $shortcut.Description = "HS Messenger - Secure Dual-Network Messaging"
    $shortcut.IconLocation = "$script:AppExe, 0"
    $shortcut.Save()

    # Desktop shortcut
    $shortcut = $shell.CreateShortcut(Join-Path $desktop "HS Messenger.lnk")
    $shortcut.TargetPath = $script:AppExe
    $shortcut.WorkingDirectory = $script:InstallRoot
    $shortcut.Description = "HS Messenger - Secure Dual-Network Messaging"
    $shortcut.IconLocation = "$script:AppExe, 0"
    $shortcut.Save()

    Write-Host "  ✓ Shortcuts created" -ForegroundColor Green
}

function Remove-HSShortcuts {
    $startMenu = [Environment]::GetFolderPath('StartMenu')
    $programs = Join-Path $startMenu "Programs\HS Messenger"
    $desktop = [Environment]::GetFolderPath('Desktop')

    Remove-Item -Path (Join-Path $programs "HS Messenger.lnk") -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $desktop "HS Messenger.lnk") -Force -ErrorAction SilentlyContinue

    # Remove empty directory
    if (Test-Path $programs) {
        Remove-Item -Path $programs -Force -ErrorAction SilentlyContinue
    }
}

function Get-HSInstalledVersion {
    if (Test-Path $script:AppExe) {
        $versionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($script:AppExe)
        return $versionInfo.FileVersion
    }
    return $null
}

function Update-HSMessenger {
    <#
    .SYNOPSIS
        Updates HS Messenger to the latest version.
    #>
    [CmdletBinding()]
    param(
        [switch]$Force
    )

    Write-Host "🔄 Checking for updates..." -ForegroundColor Cyan

    $currentVersion = Get-HSInstalledVersion
    if (-not $currentVersion) {
        Write-Host "  Not installed. Installing..." -ForegroundColor Yellow
        return Install-HSMessengerFromLatest
    }

    $releaseInfo = Invoke-HSApiRequest "GET" "/api/releases/latest"
    if (-not $releaseInfo) {
        throw "Failed to check for updates"
    }

    $latestVersion = $releaseInfo.version

    if ($currentVersion -eq $latestVersion -and -not $Force) {
        Write-Host "  ✓ Already on latest version: v$currentVersion" -ForegroundColor Green
        return $true
    }

    Write-Host "  Update available: v$currentVersion → v$latestVersion" -ForegroundColor Yellow

    # Backup user data
    Backup-HSUserData

    # Download and install
    $package = Get-HSInstaller -Version $latestVersion
    Install-HSMessenger -PackagePath $package.Path -Force

    # Restore user data
    Restore-HSUserData

    Write-Host "  ✓ Updated to v$latestVersion" -ForegroundColor Green
    return $true
}

function Backup-HSUserData {
    $backupDir = Join-Path $script:InstallRoot "backup_$(Get-Date -Format 'yyyyMMdd_HHmmss')"
    New-Item -ItemType Directory -Path $backupDir | Out-Null

    # Backup config and identity
    $configDir = $script:ConfigDir
    if (Test-Path $configDir) {
        Copy-Item -Path (Join-Path $configDir "*") -Destination $backupDir -Recurse -Force -ErrorAction SilentlyContinue
    }

    Write-Host "  ✓ User data backed up" -ForegroundColor Green
}

function Restore-HSUserData {
    # User data is in APPDATA, not in install directory, so it persists automatically
    Write-Host "  ✓ User data preserved" -ForegroundColor Green
}

function Uninstall-HSMessenger {
    <#
    .SYNOPSIS
        Uninstalls HS Messenger completely.
    #>
    [CmdletBinding()]
    param(
        [switch]$Force,
        [switch]$KeepUserData
    )

    if (-not $Force) {
        $confirm = Read-Host "⚠ This will remove HS Messenger. Continue? (y/N)"
        if ($confirm -notin @('y', 'Y', 'yes')) {
            Write-Host "Cancelled" -ForegroundColor Yellow
            return $false
        }
    }

    Write-Host "🗑 Uninstalling HS Messenger..." -ForegroundColor Cyan

    # Stop running instance
    $process = Get-Process -Name "HSMessenger" -ErrorAction SilentlyContinue
    if ($process) {
        Write-Host "  Stopping running instance..." -ForegroundColor Gray
        $process | Stop-Process -Force
        Start-Sleep -Seconds 1
    }

    # Remove shortcuts
    Remove-HSShortcuts

    # Remove install directory
    if (Test-Path $script:InstallRoot) {
        Remove-Item -Path $script:InstallRoot -Recurse -Force
        Write-Host "  ✓ Application files removed" -ForegroundColor Green
    }

    # Optionally remove user data
    if (-not $KeepUserData) {
        if (Test-Path $script:ConfigDir) {
            Remove-Item -Path $script:ConfigDir -Recurse -Force
            Write-Host "  ✓ User data removed" -ForegroundColor Green
        }
    } else {
        Write-Host "  ✓ User data preserved at $script:ConfigDir" -ForegroundColor Green
    }

    Write-Host "  ✓ Uninstall complete" -ForegroundColor Green
    return $true
}

function Get-HSStatus {
    <#
    .SYNOPSIS
        Shows HS Messenger network and backend status.
    #>
    [CmdletBinding()]
    param()

    Write-Host "📊 HS Messenger Status" -ForegroundColor Cyan
    Write-Host "=====================" -ForegroundColor Cyan

    # Installation status
    $version = Get-HSInstalledVersion
    if ($version) {
        Write-Host "  Installation: ✓ v$version" -ForegroundColor Green
        Write-Host "  Install Path: $script:InstallRoot" -ForegroundColor Gray
    } else {
        Write-Host "  Installation: ✗ Not installed" -ForegroundColor Red
    }

    # Config status
    $configFile = Join-Path $script:ConfigDir "config.json"
    if (Test-Path $configFile) {
        $config = Get-Content $configFile -Raw | ConvertFrom-Json
        Write-Host "  Config: ✓ Found" -ForegroundColor Green
        Write-Host "  Render URL: $($config.renderServerUrl)" -ForegroundColor Gray
    } else {
        Write-Host "  Config: ✗ Missing" -ForegroundColor Red
    }

    # Identity status
    $identityFile = Join-Path $script:ConfigDir "IdentityStore\identity.json"
    if (Test-Path $identityFile) {
        $identity = Get-Content $identityFile -Raw | ConvertFrom-Json
        Write-Host "  Identity: ✓ $($identity.DisplayName)" -ForegroundColor Green
        Write-Host "  Fingerprint: $($identity.PermanentFingerprint.Substring(0,16))..." -ForegroundColor Gray
    } else {
        Write-Host "  Identity: ✗ Not generated" -ForegroundColor Yellow
    }

    # Network status (if app is running)
    try {
        $response = Invoke-HSApiRequest "GET" "/api/health"
        if ($response) {
            Write-Host "  Backend: ✓ Online" -ForegroundColor Green
            Write-Host "  Backend Version: $($response.version)" -ForegroundColor Gray
        }
    } catch {
        Write-Host "  Backend: ✗ Unreachable" -ForegroundColor Red
    }

    # Trusted devices
    $trustFile = Join-Path $script:ConfigDir "IdentityStore\trusted_devices.json"
    if (Test-Path $trustFile) {
        $trusted = Get-Content $trustFile -Raw | ConvertFrom-Json
        $count = $trusted.Count
        Write-Host "  Trusted Devices: $count" -ForegroundColor Gray
        foreach ($device in $trusted) {
            Write-Host "    • $($device.DisplayName) ($($device.Fingerprint.Substring(0,12))...)" -ForegroundColor Gray
        }
    } else {
        Write-Host "  Trusted Devices: 0" -ForegroundColor Gray
    }
}

function Start-HSMessenger {
    <#
    .SYNOPSIS
        Launches the HS Messenger desktop application.
    #>
    [CmdletBinding()]
    param(
        [switch]$Wait
    )

    if (-not (Test-Path $script:AppExe)) {
        throw "HS Messenger not installed. Run 'hs go' first."
    }

    Write-Host "🚀 Launching HS Messenger..." -ForegroundColor Cyan

    $process = Start-Process -FilePath $script:AppExe -WorkingDirectory $script:InstallRoot -PassThru

    if ($Wait) {
        $process.WaitForExit()
    } else {
        Write-Host "  ✓ Launched (PID: $($process.Id))" -ForegroundColor Green
    }
}

function Invoke-HSApiRequest {
    param(
        [string]$Method,
        [string]$Endpoint,
        [object]$Body,
        [int]$Timeout = 10000
    )

    $url = "$script:RenderBaseUrl$Endpoint"

    try {
        $params = @{
            Uri = $url
            Method = $Method
            TimeoutSec = $Timeout / 1000
            Headers = @{
                "User-Agent" = "HS-Messenger-CLI/1.0"
                "Accept" = "application/json"
            }
            ContentType = "application/json"
        }

        if ($Body) {
            $params.Body = $Body | ConvertTo-Json -Depth 5
        }

        $response = Invoke-RestMethod @params
        return $response
    }
    catch {
        Write-Debug "API request failed: $($_.Exception.Message)"
        return $null
    }
}

function Install-HSMessengerFromLatest {
    $package = Get-HSInstaller
    Install-HSMessenger -PackagePath $package.Path
}

function Register-HSCommand {
    <#
    .SYNOPSIS
        Registers the `hs` command in the user's PowerShell profile.
    #>
    [CmdletBinding()]
    param(
        [switch]$Force
    )

    $profilePath = $PROFILE.CurrentUserAllHosts
    $modulePath = Join-Path $script:ModuleRoot "hs.psm1"

    if (-not (Test-Path $modulePath)) {
        throw "Module not found at $modulePath"
    }

    # Ensure profile directory exists
    $profileDir = Split-Path $profilePath -Parent
    if (-not (Test-Path $profileDir)) {
        New-Item -ItemType Directory -Path $profileDir -Force | Out-Null
    }

    # Create profile if not exists
    if (-not (Test-Path $profilePath)) {
        New-Item -ItemType File -Path $profilePath -Force | Out-Null
    }

    $importLine = "Import-Module '$modulePath'"

    $profileContent = Get-Content $profilePath -Raw -ErrorAction SilentlyContinue

    if ($profileContent -like "*Import-Module*'hsmessenger'*") {
        if (-not $Force) {
            Write-Host "  Already registered in profile" -ForegroundColor Yellow
            return
        }
        # Remove old registration
        $profileContent = $profileContent -replace "(?m)^.*Import-Module.*hsmessenger.*$", ""
    }

    # Add new registration
    $newContent = $profileContent.TrimEnd() + "`n`n# HS Messenger`n$importLine`n"
    Set-Content -Path $profilePath -Value $newContent -Encoding UTF8

    Write-Host "  ✓ Registered in PowerShell profile" -ForegroundColor Green
    Write-Host "  Restart PowerShell or run: . \$PROFILE" -ForegroundColor Gray
}

function Unregister-HSCommand {
    $profilePath = $PROFILE.CurrentUserAllHosts
    if (Test-Path $profilePath) {
        $content = Get-Content $profilePath -Raw
        $content = $content -replace "(?m)^# HS Messenger`n.*$", ""
        $content = $content -replace "(?m)^.*Import-Module.*hsmessenger.*$", ""
        Set-Content -Path $profilePath -Value $content.Trim() -Encoding UTF8
        Write-Host "  ✓ Unregistered from PowerShell profile" -ForegroundColor Green
    }
}

# Main command functions
function hs {
    <#
    .SYNOPSIS
        HS Messenger command-line interface.
    .DESCRIPTION
        Manages HS Messenger installation, updates, and launch.
    .EXAMPLE
        hs go          # Install or launch
        hs update      # Update to latest
        hs status      # Show status
        hs uninstall   # Remove HS Messenger
    #>
    [CmdletBinding()]
    param(
        [Parameter(Position = 0, Mandatory = $true)]
        [ValidateSet('go', 'update', 'status', 'uninstall', 'register', 'unregister', 'version')]
        [string]$Command,

        [switch]$Force,
        [switch]$KeepUserData,
        [switch]$Wait
    )

    try {
        switch ($Command) {
            'go' {
                # Install if needed, then launch
                if (-not (Test-Path $script:AppExe)) {
                    Write-Host "📥 HS Messenger not found. Installing..." -ForegroundColor Cyan
                    Install-HSMessengerFromLatest
                } else {
                    Write-Host "✓ HS Messenger already installed" -ForegroundColor Green
                }
                Start-HSMessenger -Wait:$Wait
            }
            'update' {
                Update-HSMessenger -Force:$Force
            }
            'status' {
                Get-HSStatus
            }
            'uninstall' {
                Uninstall-HSMessenger -Force:$Force -KeepUserData:$KeepUserData
            }
            'register' {
                Register-HSCommand -Force:$Force
            }
            'unregister' {
                Unregister-HSCommand
            }
            'version' {
                $version = Get-HSInstalledVersion
                if ($version) {
                    Write-Host "HS Messenger v$version"
                } else {
                    Write-Host "Not installed"
                }
            }
        }
    }
    catch {
        Write-Error "hs $Command failed: $($_.Exception.Message)"
        exit 1
    }
}

# Export the main function
Export-ModuleMember -Function hs, Register-HSCommand, Unregister-HSCommand