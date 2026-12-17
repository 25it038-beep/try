<#
.SYNOPSIS
    Build script for HS Messenger solution.
    Supports building, testing, packaging, and creating Render backend releases.
#>

param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [switch]$Clean,
    [switch]$Test,
    [switch]$Pack,
    [switch]$CreateRelease,
    [switch]$UploadRelease
)

$ErrorActionPreference = "Stop"

$SolutionPath = "$PSScriptRoot\..\HSMessenger.sln"
$OutputDir = "$PSScriptRoot\..\build\output"
$RootDir = "$PSScriptRoot\.."

function Write-Header {
    param([string]$Message)
    Write-Host "`n=== $Message ===" -ForegroundColor Cyan
}

function Write-Success {
    param([string]$Message)
    Write-Host "  ✓ $Message" -ForegroundColor Green
}

function Build-Solution {
    Write-Header "Building Solution ($Configuration)"
    
    $args = @(
        "build",
        $SolutionPath,
        "--configuration", $Configuration,
        "--no-restore"
    )
    
    & dotnet $args
    if ($LASTEXITCODE -ne 0) { throw "Build failed" }
    Write-Success "Solution built"
}

function Build-RenderBackend {
    Write-Header "Building Render Backend"
    
    $backendDir = "$RootDir\src\HSMessenger.RenderBackend"
    Push-Location $backendDir
    
    & npm ci
    if ($LASTEXITCODE -ne 0) { throw "npm install failed" }
    
    & npm run build
    if ($LASTEXITCODE -ne 0) { throw "TypeScript build failed" }
    
    Pop-Location
    Write-Success "Render backend built"
}

function Run-Tests {
    Write-Header "Running Tests"
    
    $args = @(
        "test",
        $SolutionPath,
        "--configuration", $Configuration,
        "--no-build",
        "--logger", "trx"
    )
    
    & dotnet $args
    if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
    Write-Success "All tests passed"
}

function Publish-Client {
    Write-Header "Publishing Client"
    
    $clientDir = "$RootDir\src\HSMessenger.Client"
    $publishDir = "$OutputDir\HSMessenger"
    
    # Get version from csproj
    $csproj = Get-Content "$clientDir\HSMessenger.Client.csproj" -Raw
    $versionMatch = [regex]::Match($csproj, '<Version>(.*?)</Version>')
    $version = if ($versionMatch.Success) { $versionMatch.Groups[1].Value } else { "1.0.0" }
    
    $args = @(
        "publish",
        "$clientDir\HSMessenger.Client.csproj",
        "--configuration", $Configuration,
        "--runtime", $Runtime,
        "--output", $publishDir,
        "--self-contained", "false",
        "-p:PublishSingleFile=true",
        "-p:EnableCompressionInSingleFile=true",
        "-p:IncludeNativeLibrariesForSelfExtract=true",
        "-p:Version=$version"
    )
    
    & dotnet $args
    if ($LASTEXITCODE -ne 0) { throw "Publish failed" }
    
    Write-Success "Client published to $publishDir (v$version)"
    return $version
}

function Create-LocalPackage {
    param([string]$Version)
    
    Write-Header "Creating Local Release Package"
    
    $packageName = "HSMessenger-$Version-$Runtime"
    $packageDir = "$OutputDir\$packageName"
    $publishDir = "$OutputDir\HSMessenger"
    
    # Copy published files
    Copy-Item -Path "$publishDir\*" -Destination $packageDir -Recurse -Force

    # Bundle PowerShell 7 hs module files inside package
    $psBundleDir = Join-Path $packageDir "powershell"
    New-Item -ItemType Directory -Path $psBundleDir -Force | Out-Null
    Copy-Item -Path "$RootDir\scripts\hs-command\hs.psm1" -Destination (Join-Path $psBundleDir "hs.psm1") -Force
    Copy-Item -Path "$RootDir\scripts\hs-command\HSMessenger.psd1" -Destination (Join-Path $psBundleDir "HSMessenger.psd1") -Force
    
    # Copy Render backend dist
    $backendDist = "$RootDir\src\HSMessenger.RenderBackend\dist"
    if (Test-Path $backendDist) {
        Copy-Item -Path "$backendDist\*" -Destination "$packageDir\backend" -Recurse -Force
    }
    
    # Create README
    @"
# HS Messenger $Version

## Windows Client
Run `HSMessenger.exe` to start the application.

## Render Backend
Deploy the `backend` folder to Render.com using the included `render.yaml`.

## Requirements
- Windows 10/11 (64-bit)
- .NET 8 Runtime
- Internet connection for Render backend (optional - local network mode works offline)

## Network Modes
- **Local Network**: Direct device-to-device over Wi-Fi/LAN (no internet required)
- **Internet / Render**: Encrypted relay via Render WebSocket backend
- **Both**: Automatic switching with preference for local network

## Security
- ECDH P-256 key exchange
- AES-256-GCM authenticated encryption
- Windows DPAPI key protection
- Explicit trust verification

"@ | Set-Content -Path "$packageDir\README.md" -Encoding UTF8
    
    # Create zip
    Compress-Archive -Path "$packageDir\*" -DestinationPath "$OutputDir\$packageName.zip" -Force
    
    Write-Success "Local package: $OutputDir\$packageName.zip"
}

function Create-RenderRelease {
    Write-Header "Creating Render Backend Release Package"
    
    Push-Location "$RootDir\src\HSMessenger.RenderBackend"
    
    & npm run release:create
    if ($LASTEXITCODE -ne 0) { throw "Release creation failed" }
    
    Pop-Location
    Write-Success "Render release package created"
}

function Upload-RenderRelease {
    Write-Header "Uploading Release to Render Backend"
    
    $backendUrl = $env:RENDER_BACKEND_URL
    $uploadToken = $env:RELEASE_UPLOAD_TOKEN
    
    if (-not $backendUrl) {
        throw "RENDER_BACKEND_URL environment variable not set"
    }
    if (-not $uploadToken) {
        throw "RELEASE_UPLOAD_TOKEN environment variable not set"
    }
    
    Push-Location "$RootDir\src\HSMessenger.RenderBackend"
    
    $env:RENDER_BACKEND_URL = $backendUrl
    $env:RELEASE_UPLOAD_TOKEN = $uploadToken
    
    & npm run release:upload
    if ($LASTEXITCODE -ne 0) { throw "Release upload failed" }
    
    Pop-Location
    Write-Success "Release uploaded to Render backend"
}

# Main
try {
    if ($Clean) {
        Write-Header "Cleaning"
        Remove-Item -Path "$OutputDir" -Recurse -Force -ErrorAction SilentlyContinue
        & dotnet clean $SolutionPath --configuration $Configuration
        Push-Location "$RootDir\src\HSMessenger.RenderBackend"
        Remove-Item -Path "dist", "packages" -Recurse -Force -ErrorAction SilentlyContinue
        Pop-Location
    }
    
    # Restore
    Write-Header "Restoring Packages"
    & dotnet restore $SolutionPath
    Push-Location "$RootDir\src\HSMessenger.RenderBackend"
    & npm ci
    Pop-Location
    Write-Success "Packages restored"
    
    # Build
    Build-Solution
    Build-RenderBackend
    
    if ($Test) {
        Run-Tests
    }
    
    if ($Pack -or $CreateRelease -or $UploadRelease) {
        $version = Publish-Client
        Create-LocalPackage -Version $version
    }
    
    if ($CreateRelease) {
        Create-RenderRelease
    }
    
    if ($UploadRelease) {
        Upload-RenderRelease
    }
    
    Write-Header "Build Complete"
    Write-Host "Output directory: $OutputDir" -ForegroundColor Green
    
    if ($CreateRelease -or $UploadRelease) {
        Write-Host "Render release packages in: $RootDir\src\HSMessenger.RenderBackend\packages" -ForegroundColor Green
    }
}
catch {
    Write-Error $_.Exception.Message
    exit 1
}