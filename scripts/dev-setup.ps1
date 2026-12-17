<#
.SYNOPSIS
    Developer Environment Setup for HS Messenger
.DESCRIPTION
    Installs all dependencies, builds the solution, and prepares
    the development environment for HS Messenger.
#>

param(
    [switch]$SkipDotNet,
    [switch]$SkipNode,
    [switch]$SkipRegister
)

$ErrorActionPreference = "Stop"

Write-Host "╔══════════════════════════════════════╗" -ForegroundColor Cyan
Write-Host "║   HS Messenger Dev Environment Setup ║" -ForegroundColor Cyan
Write-Host "╚══════════════════════════════════════╝" -ForegroundColor Cyan

# Check admin for some operations
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

function Check-Command {
    param([string]$Name, [string]$MinVersion = "")
    $cmd = Get-Command $Name -ErrorAction SilentlyContinue
    if ($cmd) {
        $version = $cmd.Version.ToString()
        Write-Host "  ✓ $Name $version" -ForegroundColor Green
        return $true
    }
    Write-Host "  ✗ $Name not found" -ForegroundColor Red
    return $false
}

Write-Host "`n🔍 Checking prerequisites..." -ForegroundColor Cyan

$checks = @(
    @{ Name = "git"; MinVersion = "" },
    @{ Name = "pwsh"; MinVersion = "7.0" },
    @{ Name = "dotnet"; MinVersion = "8.0" },
    @{ Name = "node"; MinVersion = "20.0" },
    @{ Name = "npm"; MinVersion = "" }
)

$allOk = $true
foreach ($check in $checks) {
    if (-not (Check-Command $check.Name $check.MinVersion)) {
        $allOk = $false
    }
}

if (-not $allOk) {
    Write-Host "`n⚠ Some prerequisites missing. Install them first:" -ForegroundColor Yellow
    Write-Host "  PowerShell 7+: https://github.com/PowerShell/PowerShell/releases" -ForegroundColor Gray
    Write-Host "  .NET 8 SDK: https://dotnet.microsoft.com/download/dotnet/8.0" -ForegroundColor Gray
    Write-Host "  Node.js 20+: https://nodejs.org/" -ForegroundColor Gray
    Write-Host "  Git: https://git-scm.com/" -ForegroundColor Gray
    Read-Host "Press Enter to continue anyway (build may fail)..."
}

# Install .NET workloads
if (-not $SkipDotNet) {
    Write-Host "`n🔧 Installing .NET workloads..." -ForegroundColor Cyan
    dotnet workload install wasm-tools --skip-if-installed 2>$null | Out-Null
    Write-Host "  ✓ .NET workloads ready" -ForegroundColor Green
}

# Restore and build solution
Write-Host "`n📦 Restoring .NET packages..." -ForegroundColor Cyan
dotnet restore HSMessenger.sln

Write-Host "`n🔨 Building solution..." -ForegroundColor Cyan
dotnet build HSMessenger.sln --configuration Debug --no-restore

# Install Render backend dependencies
if (-not $SkipNode) {
    Write-Host "`n📦 Installing Render backend dependencies..." -ForegroundColor Cyan
    Push-Location src/HSMessenger.RenderBackend
    npm ci
    Pop-Location
}

# Build Render backend
Write-Host "`n🔨 Building Render backend..." -ForegroundColor Cyan
Push-Location src/HSMessenger.RenderBackend
npm run build
Pop-Location

# Register hs command
if (-not $SkipRegister) {
    Write-Host "`n🔗 Registering hs command..." -ForegroundColor Cyan
    .\scripts\Register-HSCommand.ps1
}

# Run tests
Write-Host "`n🧪 Running tests..." -ForegroundColor Cyan
dotnet test HSMessenger.sln --configuration Debug --no-build --logger "console;verbosity=minimal"

Write-Host "`n╔══════════════════════════════════════╗" -ForegroundColor Green
Write-Host "║   Development Setup Complete! 🎉     ║" -ForegroundColor Green
Write-Host "╚══════════════════════════════════════╝" -ForegroundColor Green

Write-Host "`n📋 Quick commands:" -ForegroundColor Cyan
Write-Host "  hs go           # Install & launch" -ForegroundColor Gray
Write-Host "  hs status       # Check status" -ForegroundColor Gray
Write-Host "  dotnet run --project src/HSMessenger.Client" -ForegroundColor Gray
Write-Host "  cd src/HSMessenger.RenderBackend && npm run dev" -ForegroundColor Gray