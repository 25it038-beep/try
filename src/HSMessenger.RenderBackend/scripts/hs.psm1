<#
.SYNOPSIS
    HS Messenger - PowerShell 7+ Command Module
.DESCRIPTION
    Provides the `hs` command for installing, launching, updating, and managing HS Messenger.
.NOTES
    Author: HS Messenger Team
    Version: 1.0.0
#>

Set-StrictMode -Version Latest

if ($PSVersionTable.PSVersion.Major -lt 7) {
    Write-Error "HS Messenger requires PowerShell 7+. Current version: $($PSVersionTable.PSVersion). Install PowerShell 7: https://aka.ms/powershell"
    return
}

# Module configuration
$script:ModuleRoot = Split-Path $MyInvocation.MyCommand.Definition -Parent
$script:InstallRoot = Join-Path $env:LOCALAPPDATA "HSMessenger"
$script:PackageCache = Join-Path $env:LOCALAPPDATA "HS-Messenger-Cache"
$script:ConfigDir = Join-Path $env:APPDATA "HSMessenger"
$script:AppExe = Join-Path $script:InstallRoot "HSMessenger.exe"
$script:DefaultRenderBaseUrl = "https://try-ea2y.onrender.com"
$script:TrustedReleaseHosts = @(
    "try-ea2y.onrender.com",
    "github.com",
    "objects.githubusercontent.com",
    "release-assets.githubusercontent.com"
)

Import-Module Microsoft.PowerShell.Management -ErrorAction SilentlyContinue
Import-Module Microsoft.PowerShell.Utility -ErrorAction SilentlyContinue

function Get-HSConfiguredRenderUrl {
    $configFile = Join-Path $script:ConfigDir "config.json"
    if (Test-Path $configFile) {
        try {
            $cfg = Get-Content -Path $configFile -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($cfg -and $cfg.PSObject.Properties['renderServerUrl'] -and -not [string]::IsNullOrWhiteSpace($cfg.renderServerUrl)) {
                $uri = $null
                if ([Uri]::TryCreate($cfg.renderServerUrl.Trim(), [UriKind]::Absolute, [ref]$uri) -and $uri.Scheme -eq 'https') {
                    return $uri.GetLeftPart([UriPartial]::Authority).TrimEnd('/')
                }
            }
        }
        catch {
            Write-Verbose "Failed to read config.json: $($_.Exception.Message)"
        }
    }
    return $script:DefaultRenderBaseUrl
}

function Test-HSWindowsCompatibility {
    if (-not [System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Windows)) {
        throw "HS Messenger Windows client requires Windows 10 or Windows 11 (64-bit)."
    }
    if ([Environment]::OSVersion.Version.Major -lt 10) {
        throw "Windows 10 or Windows 11 is required. Detected OS version: $([Environment]::OSVersion.Version)"
    }
    if (-not [Environment]::Is64BitOperatingSystem) {
        throw "64-bit Windows (x64) is required."
    }
}

function Resolve-HSReleaseMetadata {
    param(
        [Parameter(Mandatory = $true)]$Release,
        [Parameter(Mandatory = $true)][string]$BaseUrl
    )

    if (-not $Release) {
        throw "Release metadata response was empty."
    }

    $versionProp = $Release.PSObject.Properties['version']
    $urlProp = $Release.PSObject.Properties['downloadUrl']
    $shaProp = $Release.PSObject.Properties['sha256']
    $sizeProp = $Release.PSObject.Properties['sizeBytes']

    if (-not $versionProp -or [string]::IsNullOrWhiteSpace([string]$versionProp.Value)) {
        throw "Release metadata is missing 'version'."
    }
    $version = ([string]$versionProp.Value).Trim()
    if ($version -notmatch '^[a-zA-Z0-9._-]+$' -or $version.Contains('..')) {
        throw "Release metadata contains an invalid version string: '$version'."
    }

    if (-not $urlProp -or [string]::IsNullOrWhiteSpace([string]$urlProp.Value)) {
        throw "Release metadata is missing 'downloadUrl'."
    }
    $rawUrl = ([string]$urlProp.Value).Trim()
    if ($rawUrl.StartsWith('/')) {
        $rawUrl = "$BaseUrl$rawUrl"
    }

    $downloadUri = $null
    if (-not [Uri]::TryCreate($rawUrl, [UriKind]::Absolute, [ref]$downloadUri)) {
        throw "Release metadata contains an invalid downloadUrl: '$rawUrl'."
    }
    if ($downloadUri.Scheme -ne 'https') {
        throw "Rejected insecure downloadUrl scheme '$($downloadUri.Scheme)'. HTTPS is required."
    }
    if ($script:TrustedReleaseHosts -notcontains $downloadUri.Host) {
        throw "Rejected untrusted release host '$($downloadUri.Host)'. Allowed hosts: $($script:TrustedReleaseHosts -join ', ')."
    }

    if (-not $shaProp -or [string]::IsNullOrWhiteSpace([string]$shaProp.Value)) {
        throw "Release metadata is missing mandatory 'sha256' checksum."
    }
    $sha256 = ([string]$shaProp.Value).Trim().ToLowerInvariant()
    if ($sha256 -notmatch '^[a-f0-9]{64}$') {
        throw "Release metadata contains malformed SHA-256 checksum."
    }

    if (-not $sizeProp -or [long]$sizeProp.Value -le 0) {
        throw "Release metadata contains invalid 'sizeBytes'."
    }
    $sizeBytes = [long]$sizeProp.Value

    # Optional RSA-SHA256 manifest signature verification when public key is configured
    $sigProp = $Release.PSObject.Properties['signature']
    $pubKeyPem = $env:HS_RELEASE_PUBLIC_KEY_PEM
    if (-not [string]::IsNullOrWhiteSpace($pubKeyPem) -and $sigProp -and -not [string]::IsNullOrWhiteSpace([string]$sigProp.Value)) {
        $canonical = "v1:${version}:${sha256}:${sizeBytes}:$($downloadUri.AbsoluteUri)"
        $rsa = [System.Security.Cryptography.RSA]::Create()
        try {
            $rsa.ImportFromPem($pubKeyPem)
            $dataBytes = [System.Text.Encoding]::UTF8.GetBytes($canonical)
            $sigBytes = [Convert]::FromBase64String(([string]$sigProp.Value).Trim())
            $validSig = $rsa.VerifyData(
                $dataBytes,
                $sigBytes,
                [System.Security.Cryptography.HashAlgorithmName]::SHA256,
                [System.Security.Cryptography.RSASignaturePadding]::Pkcs1
            )
            if (-not $validSig) {
                throw "Release manifest signature verification failed."
            }
        }
        finally {
            $rsa.Dispose()
        }
    }

    return [PSCustomObject]@{
        Version     = $version
        DownloadUrl = $downloadUri.AbsoluteUri
        Sha256      = $sha256
        SizeBytes   = $sizeBytes
    }
}

function Invoke-HSApiRequest {
    param(
        [Parameter(Mandatory = $true)][string]$Method,
        [Parameter(Mandatory = $true)][string]$Endpoint,
        [object]$Body,
        [int]$TimeoutSec = 15,
        [string]$BaseUrl
    )

    if (-not $BaseUrl) {
        $BaseUrl = Get-HSConfiguredRenderUrl
    }
    $url = "$($BaseUrl.TrimEnd('/'))$Endpoint"

    $params = @{
        Uri        = $url
        Method     = $Method
        TimeoutSec = $TimeoutSec
        Headers    = @{
            "User-Agent" = "HS-Messenger-CLI/1.0"
            "Accept"     = "application/json"
        }
    }

    if ($Body) {
        $params.ContentType = "application/json"
        $params.Body = $Body | ConvertTo-Json -Depth 5
    }

    return Invoke-RestMethod @params
}

function Test-HSZipPackage {
    param(
        [Parameter(Mandatory = $true)][string]$PackagePath,
        [Parameter(Mandatory = $true)][string]$StagingRoot
    )

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $fullStagingRoot = [System.IO.Path]::GetFullPath($StagingRoot).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    $foundExe = $false

    $archive = [System.IO.Compression.ZipFile]::OpenRead($PackagePath)
    try {
        if ($archive.Entries.Count -eq 0) {
            throw "Release ZIP package is empty."
        }

        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName
            if ([System.IO.Path]::IsPathRooted($name) -or $name -match '^[a-zA-Z]:') {
                throw "Rejected ZIP entry with absolute path: '$name'."
            }
            $normalized = $name.Replace('\', '/')
            if ($normalized.Split('/') -contains '..') {
                throw "Rejected ZIP entry with path traversal: '$name'."
            }

            $destPath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($StagingRoot, $name))
            if (-not $destPath.StartsWith($fullStagingRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
                throw "Rejected ZIP entry escaping target directory: '$name'."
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
        throw "Invalid release ZIP package: HSMessenger.exe not found in archive."
    }
}

function Download-HSFile {
    param(
        [Parameter(Mandatory = $true)][string]$Url,
        [Parameter(Mandatory = $true)][string]$OutputPath,
        [Parameter(Mandatory = $true)][string]$ExpectedSha256,
        [long]$ExpectedSizeBytes = 0,
        [int]$MaxRetries = 3
    )

    $ExpectedSha256 = $ExpectedSha256.Trim().ToLowerInvariant()
    if ($ExpectedSha256 -notmatch '^[a-f0-9]{64}$') {
        throw "Invalid expected SHA-256 checksum."
    }

    $parent = Split-Path $OutputPath -Parent
    if (-not (Test-Path $parent)) {
        New-Item -ItemType Directory -Path $parent -Force | Out-Null
    }

    # Reuse verified cached package if intact
    if (Test-Path $OutputPath) {
        $cachedLen = (Get-Item $OutputPath).Length
        $cachedHash = (Get-FileHash -Path $OutputPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($cachedHash -eq $ExpectedSha256 -and ($ExpectedSizeBytes -le 0 -or $cachedLen -eq $ExpectedSizeBytes)) {
            Write-Host "  ✓ Using verified cached package ($OutputPath)" -ForegroundColor Green
            return $true
        }
        Write-Warning "Cached package failed verification; removing corrupt cache entry and re-downloading."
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
                Write-Host "  Downloading... (attempt $attempt/$MaxRetries)" -ForegroundColor Gray
                $response = $client.GetAsync($Url, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
                try {
                    if (-not $response.IsSuccessStatusCode) {
                        throw "HTTP $([int]$response.StatusCode) ($($response.ReasonPhrase))"
                    }

                    $finalUri = $response.RequestMessage.RequestUri
                    if ($finalUri.Scheme -ne 'https' -or ($script:TrustedReleaseHosts -notcontains $finalUri.Host)) {
                        throw "Redirected to untrusted download host: $($finalUri.AbsoluteUri)"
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

                $actualLen = (Get-Item $tempPart).Length
                if ($ExpectedSizeBytes -gt 0 -and $actualLen -ne $ExpectedSizeBytes) {
                    throw "Downloaded size mismatch: expected $ExpectedSizeBytes bytes, got $actualLen bytes."
                }

                Write-Host "  Verifying SHA-256 checksum..." -ForegroundColor Gray
                $actualSha256 = (Get-FileHash -Path $tempPart -Algorithm SHA256).Hash.ToLowerInvariant()
                if ($actualSha256 -ne $ExpectedSha256) {
                    throw "Checksum mismatch! Expected $ExpectedSha256, got $actualSha256."
                }

                Move-Item -Path $tempPart -Destination $OutputPath -Force
                Write-Host "  ✓ Checksum verified" -ForegroundColor Green
                return $true
            }
            catch {
                Write-Warning "Download attempt $attempt failed: $($_.Exception.Message)"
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
    return $false
}

function Get-HSInstaller {
    [CmdletBinding()]
    param(
        [string]$OutputPath
    )

    $baseUrl = Get-HSConfiguredRenderUrl
    if (-not (Test-Path $script:PackageCache)) {
        New-Item -ItemType Directory -Path $script:PackageCache -Force | Out-Null
    }

    Write-Host "📦 Checking latest HS Messenger release from $baseUrl..." -ForegroundColor Cyan
    $rawRelease = Invoke-HSApiRequest -Method "GET" -Endpoint "/api/releases/latest" -BaseUrl $baseUrl -TimeoutSec 30
    $release = Resolve-HSReleaseMetadata -Release $rawRelease -BaseUrl $baseUrl

    if (-not $OutputPath) {
        $OutputPath = Join-Path $script:PackageCache "HSMessenger-$($release.Version).zip"
    }

    Write-Host "  Version: $($release.Version)" -ForegroundColor Gray
    Write-Host "  Size: $([math]::Round($release.SizeBytes / 1MB, 2)) MB" -ForegroundColor Gray

    $null = Download-HSFile -Url $release.DownloadUrl -OutputPath $OutputPath -ExpectedSha256 $release.Sha256 -ExpectedSizeBytes $release.SizeBytes

    return @{
        Path    = $OutputPath
        Version = $release.Version
        Sha256  = $release.Sha256
    }
}

function Ensure-HSDefaultConfig {
    if (-not (Test-Path $script:ConfigDir)) {
        New-Item -ItemType Directory -Path $script:ConfigDir -Force | Out-Null
    }

    $configFile = Join-Path $script:ConfigDir "config.json"
    if (-not (Test-Path $configFile)) {
        [ordered]@{
            renderServerUrl    = $script:DefaultRenderBaseUrl
            autoConnectRender  = $true
            preferLocalNetwork = $true
            localPort          = 0
            discoveryPort      = 54321
            firstRun           = $true
            installedAt        = (Get-Date).ToString("o")
        } | ConvertTo-Json -Depth 3 | Set-Content -Path $configFile -Encoding UTF8
        Write-Host "  ✓ Default configuration created at $configFile" -ForegroundColor Green
    } else {
        Write-Host "  ✓ Existing configuration preserved at $configFile" -ForegroundColor Green
    }
}

function Install-HSMessenger {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$PackagePath,
        [switch]$Force,
        [switch]$NoDesktopShortcut
    )

    Test-HSWindowsCompatibility
    Write-Host "🔧 Installing HS Messenger..." -ForegroundColor Cyan

    if ((Test-Path $script:AppExe) -and -not $Force) {
        $currentVersion = Get-HSInstalledVersion
        Write-Host "  Already installed: v$currentVersion" -ForegroundColor Yellow
        Write-Host "  Use -Force to reinstall or 'hs update' to update." -ForegroundColor Gray
        return $true
    }

    if (-not (Test-Path $PackagePath)) {
        throw "Package not found at $PackagePath"
    }

    if (-not (Test-Path $script:PackageCache)) {
        New-Item -ItemType Directory -Path $script:PackageCache -Force | Out-Null
    }

    $stagingDir = Join-Path $script:PackageCache ("staging-" + [guid]::NewGuid().ToString("N"))
    $backupDir = Join-Path $script:PackageCache ("backup-" + [guid]::NewGuid().ToString("N"))

    try {
        Write-Host "  Validating ZIP package integrity..." -ForegroundColor Gray
        Test-HSZipPackage -PackagePath $PackagePath -StagingRoot $stagingDir

        Write-Host "  Extracting to staging directory..." -ForegroundColor Gray
        New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null
        Expand-Archive -Path $PackagePath -DestinationPath $stagingDir -Force

        $stagedExe = Join-Path $stagingDir "HSMessenger.exe"
        if (-not (Test-Path $stagedExe) -or (Get-Item $stagedExe).Length -le 0) {
            throw "Validation failed: HSMessenger.exe missing or empty after extraction."
        }

        # Stop running instance if present before atomic swap
        $running = Get-Process -Name "HSMessenger" -ErrorAction SilentlyContinue
        if ($running) {
            Write-Host "  Stopping running HS Messenger instance..." -ForegroundColor Gray
            $running | Stop-Process -Force
            Start-Sleep -Seconds 1
        }

        $hadPrevious = $false
        if (Test-Path $script:InstallRoot) {
            Move-Item -Path $script:InstallRoot -Destination $backupDir -Force
            $hadPrevious = $true
        }

        try {
            Move-Item -Path $stagingDir -Destination $script:InstallRoot -Force
            if (-not (Test-Path $script:AppExe)) {
                throw "HSMessenger.exe missing after installation swap."
            }
            if ($hadPrevious -and (Test-Path $backupDir)) {
                Remove-Item -Path $backupDir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
        catch {
            if ($hadPrevious -and (Test-Path $backupDir) -and -not (Test-Path $script:InstallRoot)) {
                Move-Item -Path $backupDir -Destination $script:InstallRoot -Force -ErrorAction SilentlyContinue
            }
            throw
        }
    }
    finally {
        if (Test-Path $stagingDir) {
            Remove-Item -Path $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    Ensure-HSDefaultConfig
    New-HSShortcuts -NoDesktopShortcut:$NoDesktopShortcut

    Write-Host "  ✓ Installation complete" -ForegroundColor Green
    return $true
}

function New-HSShortcuts {
    param([switch]$NoDesktopShortcut)

    $shell = New-Object -ComObject WScript.Shell
    $startMenu = [Environment]::GetFolderPath('StartMenu')
    $programs = Join-Path $startMenu "Programs\HS Messenger"

    if (-not (Test-Path $programs)) {
        New-Item -ItemType Directory -Path $programs -Force | Out-Null
    }

    $targets = @($programs)
    if (-not $NoDesktopShortcut) {
        $targets += [Environment]::GetFolderPath('Desktop')
    }

    foreach ($location in $targets) {
        if (-not [string]::IsNullOrWhiteSpace($location)) {
            $shortcut = $shell.CreateShortcut((Join-Path $location "HS Messenger.lnk"))
            $shortcut.TargetPath = $script:AppExe
            $shortcut.WorkingDirectory = $script:InstallRoot
            $shortcut.Description = "HS Messenger - Secure Dual-Network Messaging"
            $shortcut.IconLocation = "$script:AppExe, 0"
            $shortcut.Save()
        }
    }

    Write-Host "  ✓ Shortcuts created" -ForegroundColor Green
}

function Remove-HSShortcuts {
    $startMenu = [Environment]::GetFolderPath('StartMenu')
    $programs = Join-Path $startMenu "Programs\HS Messenger"
    $desktop = [Environment]::GetFolderPath('Desktop')

    Remove-Item -Path (Join-Path $programs "HS Messenger.lnk") -Force -ErrorAction SilentlyContinue
    Remove-Item -Path (Join-Path $desktop "HS Messenger.lnk") -Force -ErrorAction SilentlyContinue

    if (Test-Path $programs) {
        Remove-Item -Path $programs -Force -ErrorAction SilentlyContinue
    }
}

function Get-HSInstalledVersion {
    if (Test-Path $script:AppExe) {
        $versionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($script:AppExe)
        if (-not [string]::IsNullOrWhiteSpace($versionInfo.FileVersion)) {
            return $versionInfo.FileVersion
        }
        return "installed"
    }
    return $null
}

function Update-HSMessenger {
    [CmdletBinding()]
    param([switch]$Force)

    Test-HSWindowsCompatibility
    Write-Host "🔄 Checking for HS Messenger updates..." -ForegroundColor Cyan

    $currentVersion = Get-HSInstalledVersion
    if (-not $currentVersion) {
        Write-Host "  HS Messenger is not installed yet. Performing clean install..." -ForegroundColor Yellow
        return Install-HSMessengerFromLatest
    }

    $baseUrl = Get-HSConfiguredRenderUrl
    $rawRelease = Invoke-HSApiRequest -Method "GET" -Endpoint "/api/releases/latest" -BaseUrl $baseUrl -TimeoutSec 30
    $release = Resolve-HSReleaseMetadata -Release $rawRelease -BaseUrl $baseUrl

    if ($currentVersion -eq $release.Version -and -not $Force) {
        Write-Host "  ✓ Already on latest version: v$currentVersion" -ForegroundColor Green
        return $true
    }

    Write-Host "  Update available: v$currentVersion -> v$($release.Version)" -ForegroundColor Yellow
    $packagePath = Join-Path $script:PackageCache "HSMessenger-$($release.Version).zip"
    $null = Download-HSFile -Url $release.DownloadUrl -OutputPath $packagePath -ExpectedSha256 $release.Sha256 -ExpectedSizeBytes $release.SizeBytes
    $null = Install-HSMessenger -PackagePath $packagePath -Force

    Write-Host "  ✓ Updated to v$($release.Version) (config and cache preserved)" -ForegroundColor Green
    return $true
}

function Uninstall-HSMessenger {
    [CmdletBinding()]
    param(
        [switch]$Force,
        [switch]$KeepUserData
    )

    if (-not $Force) {
        $confirm = Read-Host "⚠ This will remove HS Messenger from $script:InstallRoot. Continue? (y/N)"
        if ($confirm -notin @('y', 'Y', 'yes', 'YES')) {
            Write-Host "Uninstall cancelled." -ForegroundColor Yellow
            return $false
        }
    }

    Write-Host "🗑 Uninstalling HS Messenger..." -ForegroundColor Cyan

    $running = Get-Process -Name "HSMessenger" -ErrorAction SilentlyContinue
    if ($running) {
        Write-Host "  Stopping running instance..." -ForegroundColor Gray
        $running | Stop-Process -Force
        Start-Sleep -Seconds 1
    }

    Remove-HSShortcuts

    if (Test-Path $script:InstallRoot) {
        Remove-Item -Path $script:InstallRoot -Recurse -Force
        Write-Host "  ✓ Application files removed" -ForegroundColor Green
    }

    if (Test-Path $script:PackageCache) {
        Remove-Item -Path $script:PackageCache -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "  ✓ Package cache removed" -ForegroundColor Green
    }

    if (-not $KeepUserData) {
        if (Test-Path $script:ConfigDir) {
            Remove-Item -Path $script:ConfigDir -Recurse -Force
            Write-Host "  ✓ Configuration and identity data removed" -ForegroundColor Green
        }
    } else {
        Write-Host "  ✓ User data preserved at $script:ConfigDir" -ForegroundColor Green
    }

    Unregister-HSCommand
    Write-Host "  ✓ Uninstall complete" -ForegroundColor Green
    return $true
}

function Get-HSStatus {
    [CmdletBinding()]
    param()

    Write-Host "📊 HS Messenger Status" -ForegroundColor Cyan
    Write-Host "=====================" -ForegroundColor Cyan

    $version = Get-HSInstalledVersion
    if ($version) {
        Write-Host "  Installation: ✓ v$version" -ForegroundColor Green
        Write-Host "  Install Path: $script:InstallRoot" -ForegroundColor Gray
    } else {
        Write-Host "  Installation: ✗ Not installed" -ForegroundColor Red
    }

    Write-Host "  Cache Path:   $script:PackageCache" -ForegroundColor Gray

    $configFile = Join-Path $script:ConfigDir "config.json"
    $renderUrl = Get-HSConfiguredRenderUrl
    if (Test-Path $configFile) {
        Write-Host "  Config:       ✓ Found ($configFile)" -ForegroundColor Green
        Write-Host "  Backend URL:  $renderUrl" -ForegroundColor Gray
    } else {
        Write-Host "  Config:       ✗ Missing (defaulting to $renderUrl)" -ForegroundColor Yellow
    }

    $identityFile = Join-Path $script:ConfigDir "IdentityStore\identity.json"
    if (Test-Path $identityFile) {
        try {
            $identity = Get-Content $identityFile -Raw | ConvertFrom-Json
            $fp = [string]$identity.PermanentFingerprint
            $shortFp = if ($fp.Length -ge 16) { $fp.Substring(0, 16) } else { $fp }
            Write-Host "  Identity:     ✓ $($identity.DisplayName) ($shortFp...)" -ForegroundColor Green
        }
        catch {
            Write-Host "  Identity:     ⚠ Present (unreadable)" -ForegroundColor Yellow
        }
    } else {
        Write-Host "  Identity:     ○ Not generated yet (created on first launch)" -ForegroundColor Gray
    }

    try {
        $health = Invoke-HSApiRequest -Method "GET" -Endpoint "/health" -BaseUrl $renderUrl -TimeoutSec 10
        $verInfo = Invoke-HSApiRequest -Method "GET" -Endpoint "/api/version" -BaseUrl $renderUrl -TimeoutSec 10
        if ($health -and $health.status -eq 'ok') {
            $bVer = if ($verInfo -and $verInfo.version) { $verInfo.version } else { $health.version }
            Write-Host "  Backend:      ✓ Online (v$bVer, active connections: $($health.connections))" -ForegroundColor Green
        } else {
            Write-Host "  Backend:      ⚠ Unexpected response" -ForegroundColor Yellow
        }
    }
    catch {
        Write-Host "  Backend:      ✗ Unreachable ($($_.Exception.Message))" -ForegroundColor Red
    }

    try {
        $latest = Invoke-HSApiRequest -Method "GET" -Endpoint "/api/releases/latest" -BaseUrl $renderUrl -TimeoutSec 10
        if ($latest -and $latest.version) {
            Write-Host "  Latest Rel:   v$($latest.version)" -ForegroundColor Gray
        }
    }
    catch {
        Write-Host "  Latest Rel:   ○ Unavailable ($($_.Exception.Message))" -ForegroundColor Yellow
    }

    $trustFile = Join-Path $script:ConfigDir "IdentityStore\trusted_devices.json"
    if (Test-Path $trustFile) {
        try {
            $trusted = @(Get-Content $trustFile -Raw | ConvertFrom-Json)
            Write-Host "  Trusted:      $($trusted.Count) device(s)" -ForegroundColor Gray
        }
        catch {
            Write-Host "  Trusted:      0 device(s)" -ForegroundColor Gray
        }
    } else {
        Write-Host "  Trusted:      0 device(s)" -ForegroundColor Gray
    }
}

function Start-HSMessenger {
    [CmdletBinding()]
    param([switch]$Wait)

    if (-not (Test-Path $script:AppExe)) {
        throw "HS Messenger is not installed. Run 'hs go' to install and launch."
    }

    Write-Host "🚀 Launching HS Messenger..." -ForegroundColor Cyan
    $process = Start-Process -FilePath $script:AppExe -WorkingDirectory $script:InstallRoot -PassThru

    if ($Wait) {
        $process.WaitForExit()
    } else {
        Write-Host "  ✓ Launched (PID: $($process.Id))" -ForegroundColor Green
    }
}

function Install-HSMessengerFromLatest {
    $package = Get-HSInstaller
    $null = Install-HSMessenger -PackagePath $package.Path
}

function Register-HSCommand {
    [CmdletBinding()]
    param([switch]$Force)

    $profilePath = $PROFILE.CurrentUserAllHosts
    $profileDir = Split-Path $profilePath -Parent
    if (-not (Test-Path $profileDir)) {
        New-Item -ItemType Directory -Path $profileDir -Force | Out-Null
    }
    if (-not (Test-Path $profilePath)) {
        New-Item -ItemType File -Path $profilePath -Force | Out-Null
    }

    $profileContent = Get-Content -Path $profilePath -Raw -ErrorAction SilentlyContinue
    if ($null -eq $profileContent) {
        $profileContent = ""
    }

    $block = "# >>> HS Messenger >>>`nImport-Module HSMessenger`n# <<< HS Messenger <<<"

    if ($profileContent -match '# >>> HS Messenger >>>[\s\S]*?# <<< HS Messenger <<<') {
        if (-not $Force) {
            Write-Host "  ✓ Persistent 'hs' command already registered in $profilePath" -ForegroundColor Green
            return
        }
        $profileContent = [regex]::Replace($profileContent, '(?s)\r?\n?# >>> HS Messenger >>>.*?# <<< HS Messenger <<<\r?\n?', '')
    }

    $trimmed = $profileContent.TrimEnd()
    $newContent = if ([string]::IsNullOrEmpty($trimmed)) { "$block`n" } else { "$trimmed`n`n$block`n" }
    Set-Content -Path $profilePath -Value $newContent -Encoding UTF8

    Write-Host "  ✓ Registered persistent 'hs' command in $profilePath" -ForegroundColor Green
}

function Unregister-HSCommand {
    $profilePath = $PROFILE.CurrentUserAllHosts
    if (Test-Path $profilePath) {
        $content = Get-Content -Path $profilePath -Raw -ErrorAction SilentlyContinue
        if ($null -ne $content) {
            $updated = [regex]::Replace($content, '(?s)\r?\n?# >>> HS Messenger >>>.*?# <<< HS Messenger <<<\r?\n?', '')
            $updated = [regex]::Replace($updated, '(?m)^# HS Messenger\r?\n.*$', '')
            $updated = [regex]::Replace($updated, '(?m)^.*Import-Module.*(HSMessenger|hs\.psm1).*$\r?\n?', '')
            Set-Content -Path $profilePath -Value ($updated.TrimEnd() + "`n") -Encoding UTF8
            Write-Host "  ✓ Unregistered 'hs' command from $profilePath" -ForegroundColor Green
        }
    }
}

function hs {
    <#
    .SYNOPSIS
        HS Messenger command-line interface.
    .EXAMPLE
        hs go          # Install if needed and launch HS Messenger
        hs update      # Check for and install the latest verified release
        hs status      # Show installation, configuration, and backend status
        hs uninstall   # Safely uninstall HS Messenger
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
                if (-not (Test-Path $script:AppExe)) {
                    Write-Host "📥 HS Messenger not installed yet. Installing latest verified release..." -ForegroundColor Cyan
                    Install-HSMessengerFromLatest
                } else {
                    Write-Host "✓ HS Messenger is installed" -ForegroundColor Green
                }
                Ensure-HSDefaultConfig
                Start-HSMessenger -Wait:$Wait
            }
            'update' {
                $null = Update-HSMessenger -Force:$Force
            }
            'status' {
                Get-HSStatus
            }
            'uninstall' {
                $null = Uninstall-HSMessenger -Force:$Force -KeepUserData:$KeepUserData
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
    }
}

Export-ModuleMember -Function hs, Register-HSCommand, Unregister-HSCommand