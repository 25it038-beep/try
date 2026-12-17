<#
.SYNOPSIS
    HS Messenger Standalone Installer (Windows 10/11, PowerShell 7+)
.DESCRIPTION
    Downloads, verifies (SHA-256 + ZIP integrity), atomically installs HS Messenger,
    registers the persistent `hs` PowerShell 7 command (`hs go`, `hs update`,
    `hs status`, `hs uninstall`), preserves existing user configuration, and launches
    the application.

    SECURITY NOTICE:
    Piping remote scripts directly into `Invoke-Expression` (`irm <url> | iex`)
    executes remote code immediately. To inspect the installer before running it:
      irm https://try-ea2y.onrender.com/install.ps1 -OutFile Install-HSMessenger.ps1
      Get-Content .\Install-HSMessenger.ps1 | more
      pwsh -File .\Install-HSMessenger.ps1
.EXAMPLE
    irm https://try-ea2y.onrender.com/install.ps1 | iex
#>

[CmdletBinding()]
param(
    [switch]$Force,
    [switch]$NoDesktopShortcut,
    [switch]$SkipLaunch
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# Official Configuration
$RenderBaseUrl = "https://try-ea2y.onrender.com"
$TrustedReleaseHosts = @(
    "try-ea2y.onrender.com",
    "github.com",
    "objects.githubusercontent.com",
    "release-assets.githubusercontent.com"
)
$InstallRoot = Join-Path $env:LOCALAPPDATA "HSMessenger"
$PackageCache = Join-Path $env:LOCALAPPDATA "HS-Messenger-Cache"
$ConfigDir = Join-Path $env:APPDATA "HSMessenger"
$AppExe = Join-Path $InstallRoot "HSMessenger.exe"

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

function Assert-Prerequisites {
    if ($PSVersionTable.PSVersion.Major -lt 7) {
        throw "PowerShell 7+ is required (current: $($PSVersionTable.PSVersion)). If you are in Windows PowerShell 5.1, install PowerShell 7 ('winget install Microsoft.PowerShell') and run this command in 'pwsh'."
    }

    if (-not [System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Windows)) {
        throw "HS Messenger Windows Desktop client requires Windows 10 or Windows 11 (64-bit)."
    }

    if ([Environment]::OSVersion.Version.Major -lt 10) {
        throw "Windows 10 or Windows 11 is required. Detected OS: $([Environment]::OSVersion.Version)"
    }

    if (-not [Environment]::Is64BitOperatingSystem) {
        throw "64-bit Windows (x64) is required."
    }

    Write-Success "Environment verified: Windows $([Environment]::OSVersion.Version.Major) (x64), PowerShell $($PSVersionTable.PSVersion)"
}

function Test-BackendHealth {
    param([string]$BaseUrl)

    Write-Step "Checking Render backend health ($BaseUrl/health)..."
    try {
        $health = Invoke-RestMethod -Uri "$BaseUrl/health" -Method GET -TimeoutSec 20 -Headers @{
            "User-Agent" = "HS-Messenger-Installer/1.0"
            "Accept"     = "application/json"
        }
    }
    catch {
        throw "Cannot reach Render backend at $BaseUrl ($($_.Exception.Message)). Verify internet connectivity and try again."
    }

    if (-not $health -or $health.status -ne 'ok') {
        throw "Render backend health check failed at $BaseUrl/health."
    }

    Write-Success "Backend online (v$($health.version))"
}

function Get-ValidatedRelease {
    param([string]$BaseUrl)

    Write-Step "Fetching latest release metadata ($BaseUrl/api/releases/latest)..."
    try {
        $release = Invoke-RestMethod -Uri "$BaseUrl/api/releases/latest" -Method GET -TimeoutSec 30 -Headers @{
            "User-Agent" = "HS-Messenger-Installer/1.0"
            "Accept"     = "application/json"
        }
    }
    catch {
        $statusCode = $null
        if ($_.Exception.PSObject.Properties['Response'] -and $_.Exception.Response) {
            try { $statusCode = [int]$_.Exception.Response.StatusCode } catch {}
        }
        if ($statusCode -eq 404) {
            throw "No release package is currently published on $BaseUrl (/api/releases/latest returned 404). Publish a Windows release via CI/CD or 'scripts/build.ps1 -CreateRelease -UploadRelease'."
        }
        throw "Failed to fetch release metadata from $BaseUrl/api/releases/latest: $($_.Exception.Message)"
    }

    if (-not $release) {
        throw "Release metadata response was empty."
    }

    $versionProp = $release.PSObject.Properties['version']
    $urlProp = $release.PSObject.Properties['downloadUrl']
    $shaProp = $release.PSObject.Properties['sha256']
    $sizeProp = $release.PSObject.Properties['sizeBytes']

    if (-not $versionProp -or [string]::IsNullOrWhiteSpace([string]$versionProp.Value)) {
        throw "Release metadata missing 'version'."
    }
    $version = ([string]$versionProp.Value).Trim()
    if ($version -notmatch '^[a-zA-Z0-9._-]+$' -or $version.Contains('..')) {
        throw "Invalid release version format: '$version'."
    }

    if (-not $urlProp -or [string]::IsNullOrWhiteSpace([string]$urlProp.Value)) {
        throw "Release metadata missing 'downloadUrl'."
    }
    $rawUrl = ([string]$urlProp.Value).Trim()
    if ($rawUrl.StartsWith('/')) {
        $rawUrl = "$BaseUrl$rawUrl"
    }

    $uri = $null
    if (-not [Uri]::TryCreate($rawUrl, [UriKind]::Absolute, [ref]$uri)) {
        throw "Invalid release downloadUrl: '$rawUrl'."
    }
    if ($uri.Scheme -ne 'https') {
        throw "Rejected insecure download URL scheme '$($uri.Scheme)'. HTTPS is required."
    }
    if ($TrustedReleaseHosts -notcontains $uri.Host) {
        throw "Rejected untrusted release host '$($uri.Host)'. Trusted hosts: $($TrustedReleaseHosts -join ', ')."
    }

    if (-not $shaProp -or [string]::IsNullOrWhiteSpace([string]$shaProp.Value)) {
        throw "Release metadata missing mandatory 'sha256' checksum. Refusing unverified installation."
    }
    $sha256 = ([string]$shaProp.Value).Trim().ToLowerInvariant()
    if ($sha256 -notmatch '^[a-f0-9]{64}$') {
        throw "Release metadata contains malformed SHA-256 checksum. Refusing installation."
    }

    if (-not $sizeProp -or [long]$sizeProp.Value -le 0) {
        throw "Release metadata contains invalid 'sizeBytes'."
    }
    $sizeBytes = [long]$sizeProp.Value

    # Optional RSA-SHA256 manifest signature verification if public key is configured
    $sigProp = $release.PSObject.Properties['signature']
    $pubKeyPem = $env:HS_RELEASE_PUBLIC_KEY_PEM
    if (-not [string]::IsNullOrWhiteSpace($pubKeyPem) -and $sigProp -and -not [string]::IsNullOrWhiteSpace([string]$sigProp.Value)) {
        $canonical = "v1:${version}:${sha256}:${sizeBytes}:$($uri.AbsoluteUri)"
        $rsa = [System.Security.Cryptography.RSA]::Create()
        try {
            $rsa.ImportFromPem($pubKeyPem)
            $valid = $rsa.VerifyData(
                [System.Text.Encoding]::UTF8.GetBytes($canonical),
                [Convert]::FromBase64String(([string]$sigProp.Value).Trim()),
                [System.Security.Cryptography.HashAlgorithmName]::SHA256,
                [System.Security.Cryptography.RSASignaturePadding]::Pkcs1
            )
            if (-not $valid) {
                throw "Release manifest cryptographic signature verification failed."
            }
            Write-Success "Release manifest signature verified"
        }
        finally {
            $rsa.Dispose()
        }
    }

    return [PSCustomObject]@{
        Version     = $version
        DownloadUrl = $uri.AbsoluteUri
        Sha256      = $sha256
        SizeBytes   = $sizeBytes
    }
}

function Download-VerifiedPackage {
    param(
        [Parameter(Mandatory = $true)][string]$Url,
        [Parameter(Mandatory = $true)][string]$OutputPath,
        [Parameter(Mandatory = $true)][string]$ExpectedSha256,
        [Parameter(Mandatory = $true)][long]$ExpectedSizeBytes,
        [int]$MaxRetries = 3
    )

    if (-not (Test-Path $PackageCache)) {
        New-Item -ItemType Directory -Path $PackageCache -Force | Out-Null
    }

    if (Test-Path $OutputPath) {
        $existingSize = (Get-Item $OutputPath).Length
        $existingHash = (Get-FileHash -Path $OutputPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($existingHash -eq $ExpectedSha256 -and $existingSize -eq $ExpectedSizeBytes) {
            Write-Success "Verified cached package found ($OutputPath)"
            return
        }
        Write-Warning "Cached package checksum or size mismatch; removing corrupt file and re-downloading."
        Remove-Item -Path $OutputPath -Force -ErrorAction SilentlyContinue
    }

    $tempPart = "$OutputPath.part"
    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $true
    $client = [System.Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromMinutes(10)
    $client.DefaultRequestHeaders.UserAgent.ParseAdd("HS-Messenger-Installer/1.0")

    try {
        for ($attempt = 1; $attempt -le $MaxRetries; $attempt++) {
            if (Test-Path $tempPart) {
                Remove-Item -Path $tempPart -Force -ErrorAction SilentlyContinue
            }

            try {
                Write-Step "Downloading package... (attempt $attempt/$MaxRetries)"
                $response = $client.GetAsync($Url, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
                try {
                    if (-not $response.IsSuccessStatusCode) {
                        throw "Server returned HTTP $([int]$response.StatusCode) ($($response.ReasonPhrase))"
                    }

                    $finalUri = $response.RequestMessage.RequestUri
                    if ($finalUri.Scheme -ne 'https' -or ($TrustedReleaseHosts -notcontains $finalUri.Host)) {
                        throw "Download redirected to untrusted host: $($finalUri.AbsoluteUri)"
                    }

                    $totalBytes = if ($response.Content.Headers.ContentLength) { [long]$response.Content.Headers.ContentLength } else { $ExpectedSizeBytes }
                    $stream = $response.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
                    $fs = [System.IO.File]::Create($tempPart)
                    try {
                        $buffer = New-Object byte[] 65536
                        $downloaded = [long]0
                        while (($read = $stream.Read($buffer, 0, $buffer.Length)) -gt 0) {
                            $fs.Write($buffer, 0, $read)
                            $downloaded += $read
                            if ($totalBytes -gt 0) {
                                $pct = [math]::Min(100, [int](($downloaded * 100) / $totalBytes))
                                Write-Progress -Activity "Downloading HS Messenger" -Status "$([math]::Round($downloaded / 1MB, 2)) / $([math]::Round($totalBytes / 1MB, 2)) MB" -PercentComplete $pct
                            }
                        }
                    }
                    finally {
                        $fs.Dispose()
                        $stream.Dispose()
                        Write-Progress -Activity "Downloading HS Messenger" -Completed
                    }
                }
                finally {
                    $response.Dispose()
                }

                $actualSize = (Get-Item $tempPart).Length
                if ($actualSize -ne $ExpectedSizeBytes) {
                    throw "Downloaded file size mismatch: expected $ExpectedSizeBytes bytes, got $actualSize bytes."
                }

                Write-Step "Verifying SHA-256 checksum..."
                $actualSha256 = (Get-FileHash -Path $tempPart -Algorithm SHA256).Hash.ToLowerInvariant()
                if ($actualSha256 -ne $ExpectedSha256) {
                    throw "SHA-256 checksum mismatch! Expected $ExpectedSha256, got $actualSha256."
                }

                Move-Item -Path $tempPart -Destination $OutputPath -Force
                Write-Success "SHA-256 checksum verified"
                return
            }
            catch {
                Write-Warning "Attempt $attempt failed: $($_.Exception.Message)"
                if (Test-Path $tempPart) {
                    Remove-Item -Path $tempPart -Force -ErrorAction SilentlyContinue
                }
                if ($attempt -eq $MaxRetries) {
                    throw
                }
                Start-Sleep -Seconds ([math]::Min(10, $attempt * 2))
            }
        }
    }
    finally {
        $client.Dispose()
        $handler.Dispose()
    }
}

function Test-ZipIntegrity {
    param(
        [Parameter(Mandatory = $true)][string]$PackagePath,
        [Parameter(Mandatory = $true)][string]$StagingRoot
    )

    Write-Step "Validating ZIP archive contents..."
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $fullStagingRoot = [System.IO.Path]::GetFullPath($StagingRoot).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    $foundExe = $false

    $archive = [System.IO.Compression.ZipFile]::OpenRead($PackagePath)
    try {
        if ($archive.Entries.Count -eq 0) {
            throw "ZIP archive is empty."
        }

        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName
            if ([System.IO.Path]::IsPathRooted($name) -or $name -match '^[a-zA-Z]:') {
                throw "Rejected ZIP archive containing rooted path: '$name'."
            }
            $normalized = $name.Replace('\', '/')
            if ($normalized.Split('/') -contains '..') {
                throw "Rejected ZIP archive containing path traversal: '$name'."
            }

            $destPath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($StagingRoot, $name))
            if (-not $destPath.StartsWith($fullStagingRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "Rejected ZIP archive entry escaping staging directory: '$name'."
            }

            if ($normalized -ieq 'HSMessenger.exe') {
                $foundExe = $true
            }
        }
    }
    finally {
        $archive.Dispose()
    }

    if (-not $foundExe) {
        throw "Invalid package: HSMessenger.exe not found inside ZIP archive."
    }

    Write-Success "ZIP archive validated"
}

function Install-ApplicationAtomic {
    param(
        [Parameter(Mandatory = $true)][string]$PackagePath,
        [Parameter(Mandatory = $true)][string]$TargetVersion,
        [switch]$ForceInstall
    )

    if ((Test-Path $AppExe) -and -not $ForceInstall) {
        $existingVer = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($AppExe).FileVersion
        if ($existingVer -eq $TargetVersion) {
            Write-Status "HS Messenger v$existingVer is already installed and up to date." Yellow
            return
        }
        Write-Status "Updating HS Messenger (v$existingVer -> v$TargetVersion)..." Cyan
    } else {
        Write-Status "Installing HS Messenger v$TargetVersion to $InstallRoot..." Cyan
    }

    $stagingDir = Join-Path $PackageCache ("staging-" + [guid]::NewGuid().ToString("N"))
    $backupDir = Join-Path $PackageCache ("backup-" + [guid]::NewGuid().ToString("N"))

    try {
        Test-ZipIntegrity -PackagePath $PackagePath -StagingRoot $stagingDir

        Write-Step "Extracting to temporary staging directory..."
        New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null
        Expand-Archive -Path $PackagePath -DestinationPath $stagingDir -Force

        $stagedExe = Join-Path $stagingDir "HSMessenger.exe"
        if (-not (Test-Path $stagedExe) -or (Get-Item $stagedExe).Length -le 0) {
            throw "Extraction failed: HSMessenger.exe missing or empty in staging directory."
        }

        $running = Get-Process -Name "HSMessenger" -ErrorAction SilentlyContinue
        if ($running) {
            Write-Step "Stopping running HS Messenger instance..."
            $running | Stop-Process -Force
            Start-Sleep -Seconds 1
        }

        $hadPrevious = $false
        if (Test-Path $InstallRoot) {
            Move-Item -Path $InstallRoot -Destination $backupDir -Force
            $hadPrevious = $true
        }

        try {
            Move-Item -Path $stagingDir -Destination $InstallRoot -Force
            if (-not (Test-Path $AppExe)) {
                throw "HSMessenger.exe missing after installation swap."
            }
            if ($hadPrevious -and (Test-Path $backupDir)) {
                Remove-Item -Path $backupDir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
        catch {
            if ($hadPrevious -and (Test-Path $backupDir) -and -not (Test-Path $InstallRoot)) {
                Write-Warning "Restoring previous working installation..."
                Move-Item -Path $backupDir -Destination $InstallRoot -Force -ErrorAction SilentlyContinue
            }
            throw
        }
    }
    finally {
        if (Test-Path $stagingDir) {
            Remove-Item -Path $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    Write-Success "Application files installed (package cache preserved at $PackageCache)"
}

function Ensure-Configuration {
    if (-not (Test-Path $ConfigDir)) {
        New-Item -ItemType Directory -Path $ConfigDir -Force | Out-Null
    }

    $configFile = Join-Path $ConfigDir "config.json"
    if (-not (Test-Path $configFile)) {
        [ordered]@{
            renderServerUrl    = $RenderBaseUrl
            autoConnectRender  = $true
            preferLocalNetwork = $true
            localPort          = 0
            discoveryPort      = 54321
            firstRun           = $true
            installedAt        = (Get-Date).ToString("o")
        } | ConvertTo-Json -Depth 3 | Set-Content -Path $configFile -Encoding UTF8
        Write-Success "Default configuration created ($configFile)"
    } else {
        Write-Success "Existing configuration preserved ($configFile)"
    }
}

function New-ApplicationShortcuts {
    param([switch]$NoDesktop)

    Write-Step "Creating shortcuts..."
    $shell = New-Object -ComObject WScript.Shell
    $startMenu = [Environment]::GetFolderPath('StartMenu')
    $programs = Join-Path $startMenu "Programs\HS Messenger"

    if (-not (Test-Path $programs)) {
        New-Item -ItemType Directory -Path $programs -Force | Out-Null
    }

    $targets = @($programs)
    if (-not $NoDesktop) {
        $targets += [Environment]::GetFolderPath('Desktop')
    }

    foreach ($location in $targets) {
        if (-not [string]::IsNullOrWhiteSpace($location)) {
            $shortcut = $shell.CreateShortcut((Join-Path $location "HS Messenger.lnk"))
            $shortcut.TargetPath = $AppExe
            $shortcut.WorkingDirectory = $InstallRoot
            $shortcut.Description = "HS Messenger - Secure Dual-Network Messaging"
            $shortcut.IconLocation = "$AppExe, 0"
            $shortcut.Save()
        }
    }

    Write-Success "Shortcuts created"
}

function Install-PersistentHSCommand {
    Write-Step "Installing persistent 'hs' PowerShell 7 command..."
    $moduleDir = Join-Path $env:USERPROFILE "Documents\PowerShell\Modules\HSMessenger"
    if (-not (Test-Path $moduleDir)) {
        New-Item -ItemType Directory -Path $moduleDir -Force | Out-Null
    }

    $psm1Dest = Join-Path $moduleDir "hs.psm1"
    $psd1Dest = Join-Path $moduleDir "HSMessenger.psd1"

    $localPsm1 = if ($PSScriptRoot) { Join-Path $PSScriptRoot "hs.psm1" } else { $null }
    $localPsd1 = if ($PSScriptRoot) { Join-Path $PSScriptRoot "HSMessenger.psd1" } else { $null }

    if ($localPsm1 -and (Test-Path $localPsm1)) {
        Copy-Item -Path $localPsm1 -Destination $psm1Dest -Force
    } else {
        $psm1Content = Invoke-RestMethod -Uri "$RenderBaseUrl/hs.psm1" -Method GET -TimeoutSec 30 -Headers @{ "User-Agent" = "HS-Messenger-Installer/1.0" }
        if ([string]::IsNullOrWhiteSpace($psm1Content)) {
            throw "Failed to download hs.psm1 module from $RenderBaseUrl/hs.psm1."
        }
        Set-Content -Path $psm1Dest -Value $psm1Content -Encoding UTF8
    }

    if ($localPsd1 -and (Test-Path $localPsd1)) {
        Copy-Item -Path $localPsd1 -Destination $psd1Dest -Force
    } else {
        try {
            $psd1Content = Invoke-RestMethod -Uri "$RenderBaseUrl/HSMessenger.psd1" -Method GET -TimeoutSec 30 -Headers @{ "User-Agent" = "HS-Messenger-Installer/1.0" }
            if (-not [string]::IsNullOrWhiteSpace($psd1Content)) {
                Set-Content -Path $psd1Dest -Value $psd1Content -Encoding UTF8
            }
        }
        catch {
            @"
@{
    RootModule        = 'hs.psm1'
    ModuleVersion     = '1.0.0'
    GUID              = '9f7b4c2d-8e5a-4b1e-9d63-7a2e4c1b5f08'
    Author            = 'HS Messenger Team'
    Description       = 'HS Messenger PowerShell 7+ CLI module'
    PowerShellVersion = '7.0'
    FunctionsToExport = @('hs', 'Register-HSCommand', 'Unregister-HSCommand')
}
"@ | Set-Content -Path $psd1Dest -Encoding UTF8
        }
    }

    Import-Module $psd1Dest -Force -Global
    Register-HSCommand -Force
    Write-Success "Persistent 'hs' command ready (hs go, hs update, hs status, hs uninstall)"
}

function Launch-Application {
    Write-Status "Launching HS Messenger..." Cyan
    $process = Start-Process -FilePath $AppExe -WorkingDirectory $InstallRoot -PassThru
    Write-Success "Launched (PID: $($process.Id))"
}

# ==================== MAIN ====================
try {
    Write-Host "`n╔══════════════════════════════════════╗" -ForegroundColor Cyan
    Write-Host "║     HS Messenger Installer v1.0      ║" -ForegroundColor Cyan
    Write-Host "║   Secure Dual-Network Messaging      ║" -ForegroundColor Cyan
    Write-Host "╚══════════════════════════════════════╝" -ForegroundColor Cyan

    Assert-Prerequisites
    Test-BackendHealth -BaseUrl $RenderBaseUrl

    $release = Get-ValidatedRelease -BaseUrl $RenderBaseUrl
    Write-Step "Latest Release: v$($release.Version) ($([math]::Round($release.SizeBytes / 1MB, 2)) MB)"

    $packagePath = Join-Path $PackageCache "HSMessenger-$($release.Version).zip"
    Download-VerifiedPackage -Url $release.DownloadUrl -OutputPath $packagePath -ExpectedSha256 $release.Sha256 -ExpectedSizeBytes $release.SizeBytes

    Install-ApplicationAtomic -PackagePath $packagePath -TargetVersion $release.Version -ForceInstall:$Force
    New-ApplicationShortcuts -NoDesktop:$NoDesktopShortcut
    Ensure-Configuration
    Install-PersistentHSCommand

    if (-not $SkipLaunch) {
        Launch-Application
    }

    Write-Host "`n╔══════════════════════════════════════╗" -ForegroundColor Green
    Write-Host "║   Installation Complete! 🎉          ║" -ForegroundColor Green
    Write-Host "╚══════════════════════════════════════╝" -ForegroundColor Green
    Write-Host "`nEvery subsequent launch, simply run:" -ForegroundColor White
    Write-Host "  hs go" -ForegroundColor Cyan
    Write-Host "`nOther commands:" -ForegroundColor Gray
    Write-Host "  hs update    | hs status    | hs uninstall`n" -ForegroundColor Gray
}
catch {
    Write-Host "`n╔══════════════════════════════════════╗" -ForegroundColor Red
    Write-Host "║   Installation Failed                ║" -ForegroundColor Red
    Write-Host "╚══════════════════════════════════════╝" -ForegroundColor Red
    Write-ErrorMsg $_.Exception.Message
    throw
}