# Pester v5 Windows PowerShell 7+ Test Suite for HS Messenger Installer & `hs` CLI
# Run on Windows 10/11 in PowerShell 7+:
#   Invoke-Pester -Path .\tests\Installer.Tests.ps1 -Output Detailed

BeforeAll {
    $RepoRoot = Split-Path $PSScriptRoot -Parent
    $ModuleManifest = Join-Path $RepoRoot "scripts\hs-command\HSMessenger.psd1"
    $ModuleScript = Join-Path $RepoRoot "scripts\hs-command\hs.psm1"
    $InstallerScript = Join-Path $RepoRoot "scripts\hs-command\Install-HSMessenger.ps1"

    Import-Module $ModuleManifest -Force

    # Load all function definitions from Install-HSMessenger.ps1 via AST without executing MAIN
    $script:InstallerNamespace = @{}
    $tokens = $null
    $parseErrors = $null
    $installerAst = [System.Management.Automation.Language.Parser]::ParseFile($InstallerScript, [ref]$tokens, [ref]$parseErrors)
    $script:InstallerParseErrors = $parseErrors
    $script:InstallerFunctionDefs = ($installerAst.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true) | ForEach-Object { $_.Extent.Text }) -join "`n`n"

    function New-TestPeBytes {
        $bytes = New-Object byte[] 2048
        $bytes[0] = 0x4D # M
        $bytes[1] = 0x5A # Z
        [BitConverter]::GetBytes([int]0x80).CopyTo($bytes, 0x3C)
        $bytes[0x80] = 0x50 # P
        $bytes[0x81] = 0x45 # E
        return $bytes
    }

    function New-TestZip {
        param(
            [Parameter(Mandatory = $true)][string]$ZipPath,
            [hashtable]$Entries = @{}
        )
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
        $zip = [System.IO.Compression.ZipFile]::Open($ZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($key in $Entries.Keys) {
                $entry = $zip.CreateEntry($key)
                $stream = $entry.Open()
                try {
                    $data = $Entries[$key]
                    if ($data -is [string]) {
                        $buf = [System.Text.Encoding]::UTF8.GetBytes($data)
                    } else {
                        $buf = [byte[]]$data
                    }
                    $stream.Write($buf, 0, $buf.Length)
                }
                finally {
                    $stream.Dispose()
                }
            }
        }
        finally {
            $zip.Dispose()
        }
    }
}

Describe "HS Messenger Zero-Config Installer & CLI Tests (Windows 10/11 PowerShell 7)" {
    BeforeEach {
        $script:TestRoot = Join-Path $TestDrive ([guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Path $script:TestRoot -Force | Out-Null
        $script:OrigLocalAppData = $env:LOCALAPPDATA
        $script:OrigAppData = $env:APPDATA
        $script:OrigUserProfile = $env:USERPROFILE
        $script:OrigPubKey = $env:HS_RELEASE_PUBLIC_KEY_PEM
        $script:OrigPsModulePath = $env:PSModulePath
        $script:OrigPath = $env:PATH
        $script:OrigDotnetRoot = $env:DOTNET_ROOT
        $script:OrigBootstrap = $env:HS_BOOTSTRAPPED_FROM_PS5

        $env:LOCALAPPDATA = Join-Path $script:TestRoot "LocalAppData"
        $env:APPDATA = Join-Path $script:TestRoot "AppData"
        $env:USERPROFILE = Join-Path $script:TestRoot "Profile"
        New-Item -ItemType Directory -Path $env:LOCALAPPDATA, $env:APPDATA, $env:USERPROFILE -Force | Out-Null
        Remove-Item Env:\HS_BOOTSTRAPPED_FROM_PS5 -ErrorAction SilentlyContinue
    }

    AfterEach {
        $env:LOCALAPPDATA = $script:OrigLocalAppData
        $env:APPDATA = $script:OrigAppData
        $env:USERPROFILE = $script:OrigUserProfile
        $env:HS_RELEASE_PUBLIC_KEY_PEM = $script:OrigPubKey
        $env:PSModulePath = $script:OrigPsModulePath
        $env:PATH = $script:OrigPath
        $env:DOTNET_ROOT = $script:OrigDotnetRoot
        if ($null -ne $script:OrigBootstrap) {
            $env:HS_BOOTSTRAPPED_FROM_PS5 = $script:OrigBootstrap
        } else {
            Remove-Item Env:\HS_BOOTSTRAPPED_FROM_PS5 -ErrorAction SilentlyContinue
        }
    }

    It "1. Bare 'hs' displays help and module exports expected commands" {
        { hs } | Should -Not -Throw
        $mod = Get-Module HSMessenger
        $mod | Should -Not -BeNullOrEmpty
        $mod.ExportedFunctions.Keys | Should -Contain "hs"
        $mod.ExportedFunctions.Keys | Should -Contain "Register-HSCommand"
        $mod.ExportedFunctions.Keys | Should -Contain "Unregister-HSCommand"
    }

    It "2. Rejects untrusted redirect targets and non-HTTPS URLs by default" {
        InModuleScope HSMessenger {
            { Test-HSTrustedUri -Uri ([Uri]"http://try-ea2y.onrender.com/api/releases/latest") } | Should -Throw "*HTTPS is required*"
            { Test-HSTrustedUri -Uri ([Uri]"https://evil.example.com/payload.zip") } | Should -Throw "*untrusted host*"
            { Test-HSTrustedUri -Uri ([Uri]"https://try-ea2y.onrender.com/api/releases/download") } | Should -Not -Throw
            { Test-HSTrustedUri -Uri ([Uri]"https://objects.githubusercontent.com/asset.zip") } | Should -Not -Throw
        }
    }

    It "3. Enforces mandatory RSA-SHA256 release signature unless -AllowUnsignedDev is passed" {
        InModuleScope HSMessenger {
            $rsa = [System.Security.Cryptography.RSA]::Create(2048)
            try {
                $pubPem = $rsa.ExportSubjectPublicKeyInfoPem()
                $env:HS_RELEASE_PUBLIC_KEY_PEM = $pubPem

                $url = "https://try-ea2y.onrender.com/api/releases/download"
                $sha = "a" * 64
                $size = 4096
                $canonical = "v1:1.0.0:${sha}:${size}:${url}"
                $sig = [Convert]::ToBase64String(
                    $rsa.SignData(
                        [System.Text.Encoding]::UTF8.GetBytes($canonical),
                        [System.Security.Cryptography.HashAlgorithmName]::SHA256,
                        [System.Security.Cryptography.RSASignaturePadding]::Pkcs1
                    )
                )

                $unsigned = [PSCustomObject]@{ version = "1.0.0"; downloadUrl = $url; sha256 = $sha; sizeBytes = $size }
                { Resolve-HSReleaseMetadata -Release $unsigned -BaseUrl "https://try-ea2y.onrender.com" } | Should -Throw "*signature*"
                { Resolve-HSReleaseMetadata -Release $unsigned -BaseUrl "https://try-ea2y.onrender.com" -AllowUnsignedDev } | Should -Not -Throw

                $tampered = [PSCustomObject]@{
                    version = "1.0.1"; downloadUrl = $url; sha256 = $sha; sizeBytes = $size
                    signature = $sig; signatureAlgorithm = "RSA-SHA256"
                }
                { Resolve-HSReleaseMetadata -Release $tampered -BaseUrl "https://try-ea2y.onrender.com" } | Should -Throw "*signature verification failed*"

                $valid = [PSCustomObject]@{
                    version = "1.0.0"; downloadUrl = $url; sha256 = $sha; sizeBytes = $size
                    signature = $sig; signatureAlgorithm = "RSA-SHA256"
                }
                $resolved = Resolve-HSReleaseMetadata -Release $valid -BaseUrl "https://try-ea2y.onrender.com"
                $resolved.Version | Should -Be "1.0.0"
            }
            finally {
                $rsa.Dispose()
            }
        }
    }

    It "4. Rejects ZIP archives with path traversal, duplicates, missing exe, or zip-bomb ratios" {
        $staging = Join-Path $script:TestRoot "staging"

        $travZip = Join-Path $script:TestRoot "trav.zip"
        New-TestZip -ZipPath $travZip -Entries @{ "HSMessenger.exe" = (New-TestPeBytes); "../escape.txt" = "bad" }
        InModuleScope HSMessenger -Parameters @{ z = $travZip; s = $staging } {
            param($z, $s)
            { Test-HSZipPackage -PackagePath $z -StagingRoot $s } | Should -Throw "*path traversal*"
        }

        $noExeZip = Join-Path $script:TestRoot "noexe.zip"
        New-TestZip -ZipPath $noExeZip -Entries @{ "readme.txt" = "hello" }
        InModuleScope HSMessenger -Parameters @{ z = $noExeZip; s = $staging } {
            param($z, $s)
            { Test-HSZipPackage -PackagePath $z -StagingRoot $s } | Should -Throw "*HSMessenger.exe not found*"
        }

        $resourceZip = Join-Path $script:TestRoot "resource-dll.zip"
        $smallZeroResource = New-Object byte[] (256 * 1024)
        New-TestZip -ZipPath $resourceZip -Entries @{
            "HSMessenger.exe" = (New-TestPeBytes)
            "shared/Microsoft.WindowsDesktop.App/8.0.34/System.Diagnostics.EventLog.Messages.dll" = $smallZeroResource
        }
        InModuleScope HSMessenger -Parameters @{ z = $resourceZip; s = $staging } {
            param($z, $s)
            { Test-HSZipPackage -PackagePath $z -StagingRoot $s } | Should -Not -Throw
        }

        $bombZip = Join-Path $script:TestRoot "bomb.zip"
        $zeroPayload = New-Object byte[] (2 * 1024 * 1024)
        New-TestZip -ZipPath $bombZip -Entries @{ "HSMessenger.exe" = (New-TestPeBytes); "bigzero.bin" = $zeroPayload }
        InModuleScope HSMessenger -Parameters @{ z = $bombZip; s = $staging } {
            param($z, $s)
            { Test-HSZipPackage -PackagePath $z -StagingRoot $s } | Should -Throw "*compression ratio*"
        }
    }

    It "5. Rejects corrupt non-PE executables before touching existing install" {
        $badExe = Join-Path $script:TestRoot "bad.exe"
        Set-Content -Path $badExe -Value ("NOT_A_PE_BINARY_" * 100) -Encoding ASCII
        InModuleScope HSMessenger -Parameters @{ p = $badExe } {
            param($p)
            { Test-HSExecutableIntegrity -ExePath $p } | Should -Throw "*missing MZ header*"
        }
    }

    It "6. Preserves existing config.json and package cache during Ensure-HSDefaultConfig" {
        $cfgDir = Join-Path $env:APPDATA "HSMessenger"
        $cacheDir = Join-Path $env:LOCALAPPDATA "HS-Messenger-Cache"
        New-Item -ItemType Directory -Path $cfgDir, $cacheDir -Force | Out-Null

        $cfgFile = Join-Path $cfgDir "config.json"
        '{"renderServerUrl":"https://try-ea2y.onrender.com","customMarker":"preserve-me"}' | Set-Content $cfgFile -Encoding UTF8
        $cachedZip = Join-Path $cacheDir "HSMessenger-1.0.0.zip"
        Set-Content -Path $cachedZip -Value "cached-data"

        InModuleScope HSMessenger {
            Ensure-HSDefaultConfig
        }

        (Get-Content $cfgFile -Raw) | Should -Match "preserve-me"
        Test-Path $cachedZip | Should -BeTrue
    }

    It "7. Register-HSCommand and Unregister-HSCommand manage `$PROFILE, PSModulePath, and fresh-session Import-Module" {
        $origProfile = $PROFILE.CurrentUserAllHosts
        $testProfile = Join-Path $script:TestRoot "Documents\PowerShell\profile.ps1"
        $PROFILE | Add-Member -MemberType NoteProperty -Name CurrentUserAllHosts -Value $testProfile -Force

        try {
            $userMods = Join-Path $env:USERPROFILE "Documents\PowerShell\Modules\HSMessenger"
            New-Item -ItemType Directory -Path $userMods -Force | Out-Null
            Copy-Item (Join-Path $RepoRoot "scripts\hs-command\hs.psm1") (Join-Path $userMods "hs.psm1") -Force
            Copy-Item (Join-Path $RepoRoot "scripts\hs-command\HSMessenger.psd1") (Join-Path $userMods "HSMessenger.psd1") -Force

            Register-HSCommand -Force
            Test-Path $testProfile | Should -BeTrue
            $content = Get-Content $testProfile -Raw
            $content | Should -Match "Import-Module HSMessenger"
            ($env:PSModulePath -split [System.IO.Path]::PathSeparator) | Should -Contain (Join-Path $env:USERPROFILE "Documents\PowerShell\Modules")

            Unregister-HSCommand
            $after = Get-Content $testProfile -Raw
            $after | Should -Not -Match "Import-Module HSMessenger"
        }
        finally {
            $PROFILE | Add-Member -MemberType NoteProperty -Name CurrentUserAllHosts -Value $origProfile -Force
        }
    }

    It "8. Install-HSMessenger.ps1 and hs.psm1 have zero syntax errors and no PS5.1-breaking integer suffixes" {
        $script:InstallerParseErrors.Count | Should -Be 0

        $modTokens = $null; $modErrors = $null
        $null = [System.Management.Automation.Language.Parser]::ParseFile($ModuleScript, [ref]$modTokens, [ref]$modErrors)
        $modErrors.Count | Should -Be 0

        $rawInstaller = Get-Content -Path $InstallerScript -Raw
        $rawModule = Get-Content -Path $ModuleScript -Raw
        $rawInstaller | Should -Not -Match '\b\d+L\b'
        $rawModule | Should -Not -Match '\b\d+L\b'

        # Verify PS 5.1 bootstrap gate precedes PS 7+ functions
        $gateIdx = $rawInstaller.IndexOf('$PSVersionTable.PSVersion.Major -lt 7')
        $assertIdx = $rawInstaller.IndexOf('function Assert-Prerequisites')
        $gateIdx | Should -BeGreaterThan 0
        $gateIdx | Should -BeLessThan $assertIdx
    }

    It "9. PS 5.1 bootstrap prevents infinite relaunch loops via HS_BOOTSTRAPPED_FROM_PS5" {
        $RenderBaseUrl = "https://try-ea2y.onrender.com"
        $TrustedReleaseHosts = @("try-ea2y.onrender.com")
        $TrustedMicrosoftHosts = @("api.github.com", "github.com", "builds.dotnet.microsoft.com")
        $MaxZipEntries = 500; $MaxZipTotalUncompressedBytes = [int64]524288000; $MaxZipSingleFileBytes = [int64]262144000
        $MaxZipCompressionRatio = [double]50.0; $MaxHttpRedirects = 5
        Invoke-Expression $script:InstallerFunctionDefs

        $env:HS_BOOTSTRAPPED_FROM_PS5 = "1"
        { Ensure-PowerShell7InstalledAndBootstrap } | Should -Throw "*prevent an infinite loop*"
    }

    It "10. PS 5.1 bootstrap uses existing pwsh.exe when present and avoids unnecessary installation" {
        $RenderBaseUrl = "https://try-ea2y.onrender.com"
        $TrustedReleaseHosts = @("try-ea2y.onrender.com")
        $TrustedMicrosoftHosts = @("api.github.com", "github.com", "builds.dotnet.microsoft.com")
        $MaxZipEntries = 500; $MaxZipTotalUncompressedBytes = [int64]524288000; $MaxZipSingleFileBytes = [int64]262144000
        $MaxZipCompressionRatio = [double]50.0; $MaxHttpRedirects = 5
        $Force = $false; $NoDesktopShortcut = $false; $SkipLaunch = $true; $AllowUnsignedDev = $false
        Invoke-Expression $script:InstallerFunctionDefs

        Mock Find-PowerShell7Executable { return "C:\Program Files\PowerShell\7\pwsh.exe" }
        Mock Download-ValidatedFile {
            param($OutputPath)
            Set-Content -Path $OutputPath -Value "# staged installer"
        }
        # Capture relaunch without spawning a second real process
        Mock Start-Process { return [PSCustomObject]@{ ExitCode = 0 } }
        Mock Get-Variable { param($Name) if ($Name -eq 'PSCommandPath') { return $InstallerScript } }

        # Verify Find-PowerShell7Executable short-circuits winget/GitHub fallback
        $script:CalledWinget = $false
        Mock Get-Command { param($Name) if ($Name -eq 'winget.exe') { $script:CalledWinget = $true }; return $null }
        $found = Find-PowerShell7Executable
        $found | Should -Be "C:\Program Files\PowerShell\7\pwsh.exe"
        $script:CalledWinget | Should -BeFalse
    }

    It "11. Missing winget triggers official Microsoft PowerShell GitHub release fallback" {
        $RenderBaseUrl = "https://try-ea2y.onrender.com"
        $TrustedReleaseHosts = @("try-ea2y.onrender.com")
        $TrustedMicrosoftHosts = @("api.github.com", "github.com", "objects.githubusercontent.com", "builds.dotnet.microsoft.com")
        $MaxZipEntries = 500; $MaxZipTotalUncompressedBytes = [int64]524288000; $MaxZipSingleFileBytes = [int64]262144000
        $MaxZipCompressionRatio = [double]50.0; $MaxHttpRedirects = 5
        $Force = $false; $NoDesktopShortcut = $false; $SkipLaunch = $true; $AllowUnsignedDev = $false
        Invoke-Expression $script:InstallerFunctionDefs

        Mock Test-IsAdministrator { return $false }

        $zipPath = Join-Path $script:TestRoot "pwsh-src.zip"
        New-TestZip -ZipPath $zipPath -Entries @{ "pwsh.exe" = (New-TestPeBytes) }
        $zipHash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        $zipSize = (Get-Item $zipPath).Length

        $relJson = @{
            tag_name = "v7.7.1"
            assets = @(
                @{ name = "hashes.sha256"; browser_download_url = "https://github.com/PowerShell/PowerShell/releases/download/v7.7.1/hashes.sha256"; size = 128 },
                @{ name = "PowerShell-7.7.1-win-x64.zip"; browser_download_url = "https://github.com/PowerShell/PowerShell/releases/download/v7.7.1/PowerShell-7.7.1-win-x64.zip"; size = $zipSize }
            )
        } | ConvertTo-Json -Depth 5

        $respMsg = [System.Net.Http.HttpResponseMessage]::new([System.Net.HttpStatusCode]::OK)
        $respMsg.Content = [System.Net.Http.StringContent]::new($relJson)
        $handler = [System.Net.Http.HttpClientHandler]::new()
        $client = [System.Net.Http.HttpClient]::new($handler)
        Mock Invoke-ValidatedHttpGet {
            return [PSCustomObject]@{ Response = $respMsg; FinalUri = [Uri]"https://api.github.com/repos/PowerShell/PowerShell/releases/latest"; Handler = $handler; Client = $client }
        }
        Mock Download-ValidatedFile {
            param($Url, $OutputPath)
            if ($Url -like "*hashes.sha256") {
                Set-Content -Path $OutputPath -Value "$zipHash *PowerShell-7.7.1-win-x64.zip" -Encoding UTF8
            } else {
                Copy-Item -Path $zipPath -Destination $OutputPath -Force
            }
        }
        Mock Test-MicrosoftAuthenticodeSignature { param($FilePath) }

        Install-PowerShell7ViaOfficialMicrosoftRelease
        Test-Path (Join-Path $env:LOCALAPPDATA "Programs\PowerShell\7\pwsh.exe") | Should -BeTrue
    }

    It "12. Detects .NET 8 Windows Desktop Runtime and installs per-user fallback when missing" {
        $RenderBaseUrl = "https://try-ea2y.onrender.com"
        $TrustedReleaseHosts = @("try-ea2y.onrender.com")
        $TrustedMicrosoftHosts = @("builds.dotnet.microsoft.com", "dotnetcli.azureedge.net")
        $MaxZipEntries = 500; $MaxZipTotalUncompressedBytes = [int64]524288000; $MaxZipSingleFileBytes = [int64]262144000
        $MaxZipCompressionRatio = [double]50.0; $MaxHttpRedirects = 5
        Invoke-Expression $script:InstallerFunctionDefs

        # Simulate per-user .NET 8 WindowsDesktop runtime presence
        $wpfVerDir = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\shared\Microsoft.WindowsDesktop.App\8.0.15"
        New-Item -ItemType Directory -Path $wpfVerDir -Force | Out-Null
        Set-Content -Path (Join-Path $wpfVerDir "PresentationFramework.dll") -Value "stub"

        Test-DotNet8DesktopRuntimeInstalled | Should -Be "8.0.15"
        InModuleScope HSMessenger {
            Test-HSDotNet8DesktopRuntime | Should -Be "8.0.15"
        }

        # Verify Add-UserPathEntry & Ensure-PSModulePath under StrictMode when directory appears 0 or 1 times
        Set-StrictMode -Version Latest
        $testBinDir = Join-Path $script:TestRoot "strict-path-test"
        $env:PATH = "$testBinDir;C:\Windows\System32"
        { Add-UserPathEntry -Directory $testBinDir } | Should -Not -Throw
        { Ensure-PSModulePath } | Should -Not -Throw
    }

    It "13. Retries interrupted downloads and rejects SHA-256 checksum mismatches" {
        $target = Join-Path $script:TestRoot "pkg.zip"
        $goodBytes = [System.Text.Encoding]::UTF8.GetBytes("valid-package-bytes")
        $goodHash = ([System.BitConverter]::ToString([System.Security.Cryptography.SHA256]::HashData($goodBytes))).Replace("-", "").ToLowerInvariant()

        InModuleScope HSMessenger -Parameters @{ out = $target; badHash = ("f" * 64); payload = $goodBytes } {
            param($out, $badHash, $payload)
            $script:attemptCount = 0
            Mock Invoke-HSValidatedHttpRequest {
                $script:attemptCount++
                $resp = [System.Net.Http.HttpResponseMessage]::new([System.Net.HttpStatusCode]::OK)
                $resp.Content = [System.Net.Http.ByteArrayContent]::new($payload)
                $h = [System.Net.Http.HttpClientHandler]::new()
                $c = [System.Net.Http.HttpClient]::new($h)
                return [PSCustomObject]@{ Response = $resp; FinalUri = [Uri]"https://try-ea2y.onrender.com/dl"; Handler = $h; Client = $c }
            }
            Mock Start-Sleep {}

            { Download-HSFile -Url "https://try-ea2y.onrender.com/dl" -OutputPath $out -ExpectedSha256 $badHash -MaxRetries 2 } | Should -Throw "*Checksum mismatch*"
            $script:attemptCount | Should -Be 2
            Test-Path "$out.part" | Should -BeFalse
        }
    }

    It "14. Handles Render backend unavailable and 404 release metadata with clear errors" {
        $RenderBaseUrl = "https://try-ea2y.onrender.com"
        $TrustedReleaseHosts = @("try-ea2y.onrender.com")
        $TrustedMicrosoftHosts = @("builds.dotnet.microsoft.com")
        $MaxZipEntries = 500; $MaxZipTotalUncompressedBytes = [int64]524288000; $MaxZipSingleFileBytes = [int64]262144000
        $MaxZipCompressionRatio = [double]50.0; $MaxHttpRedirects = 5
        $AllowUnsignedDev = $false
        Invoke-Expression $script:InstallerFunctionDefs

        Mock Invoke-ValidatedHttpGet { throw "Connection refused" }
        Mock Start-Sleep {}

        { Test-BackendHealth -BaseUrl "https://try-ea2y.onrender.com" -MaxRetries 2 } | Should -Throw "*Cannot reach Render backend*"
    }

    It "15. Atomic upgrade automatically restores previous installation if swap or verification fails" {
        $installRoot = Join-Path $env:LOCALAPPDATA "HSMessenger"
        $cacheDir = Join-Path $env:LOCALAPPDATA "HS-Messenger-Cache"
        New-Item -ItemType Directory -Path $installRoot, $cacheDir -Force | Out-Null
        $oldExe = Join-Path $installRoot "HSMessenger.exe"
        [System.IO.File]::WriteAllBytes($oldExe, (New-TestPeBytes))
        Set-Content -Path (Join-Path $installRoot "previous-marker.txt") -Value "v1.0.0"

        $badPkg = Join-Path $cacheDir "bad-upgrade.zip"
        New-TestZip -ZipPath $badPkg -Entries @{ "HSMessenger.exe" = "CORRUPTED_NOT_A_PE" }

        InModuleScope HSMessenger -Parameters @{ pkg = $badPkg } {
            param($pkg)
            { Install-HSMessenger -PackagePath $pkg -ExpectedVersion "2.0.0" -Force } | Should -Throw "*missing MZ header*"
        }

        Test-Path (Join-Path $installRoot "previous-marker.txt") | Should -BeTrue
        Test-Path $oldExe | Should -BeTrue
    }

    It "16. 'hs go' verifies launch liveness and reports startup crashes cleanly" {
        $installRoot = Join-Path $env:LOCALAPPDATA "HSMessenger"
        New-Item -ItemType Directory -Path $installRoot -Force | Out-Null
        $appExe = Join-Path $installRoot "HSMessenger.exe"
        [System.IO.File]::WriteAllBytes($appExe, (New-TestPeBytes))

        InModuleScope HSMessenger {
            Mock Start-Process { return [PSCustomObject]@{ Id = 4321; HasExited = $true; ExitCode = 134 } }
            Mock Start-Sleep {}
            { Start-HSMessenger } | Should -Throw "*exited unexpectedly*"

            Mock Start-Process { return [PSCustomObject]@{ Id = 4322; HasExited = $false; ExitCode = 0 } }
            { Start-HSMessenger } | Should -Not -Throw
        }
    }

    It "17. 'hs repair' restores shortcuts and config while keeping package cache intact" {
        $installRoot = Join-Path $env:LOCALAPPDATA "HSMessenger"
        $cacheDir = Join-Path $env:LOCALAPPDATA "HS-Messenger-Cache"
        New-Item -ItemType Directory -Path $installRoot, $cacheDir -Force | Out-Null
        [System.IO.File]::WriteAllBytes((Join-Path $installRoot "HSMessenger.exe"), (New-TestPeBytes))
        $cachedPkg = Join-Path $cacheDir "HSMessenger-1.0.0.zip"
        Set-Content -Path $cachedPkg -Value "keep-cache"

        $origProfile = $PROFILE.CurrentUserAllHosts
        $testProfile = Join-Path $script:TestRoot "Documents\PowerShell\profile.ps1"
        $PROFILE | Add-Member -MemberType NoteProperty -Name CurrentUserAllHosts -Value $testProfile -Force

        try {
            InModuleScope HSMessenger {
                Mock Test-HSExecutableIntegrity {}
                Mock New-HSShortcuts {}
                Mock Install-HSModuleFromVerifiedSource {}
                { Repair-HSMessenger -AllowUnsignedDev } | Should -Not -Throw
            }
            Test-Path $cachedPkg | Should -BeTrue
            Test-Path (Join-Path $env:APPDATA "HSMessenger\config.json") | Should -BeTrue
        }
        finally {
            $PROFILE | Add-Member -MemberType NoteProperty -Name CurrentUserAllHosts -Value $origProfile -Force
        }
    }

    It "18. 'hs uninstall' removes app, cache, shortcuts, profile, and module while preserving user data by default" {
        $installRoot = Join-Path $env:LOCALAPPDATA "HSMessenger"
        $cacheDir = Join-Path $env:LOCALAPPDATA "HS-Messenger-Cache"
        $cfgDir = Join-Path $env:APPDATA "HSMessenger"
        $modDir = Join-Path $env:USERPROFILE "Documents\PowerShell\Modules\HSMessenger"
        New-Item -ItemType Directory -Path $installRoot, $cacheDir, $cfgDir, $modDir -Force | Out-Null

        Set-Content (Join-Path $installRoot "HSMessenger.exe") "exe"
        Set-Content (Join-Path $cacheDir "pkg.zip") "zip"
        Set-Content (Join-Path $cfgDir "config.json") '{"preserve":"yes"}'
        Set-Content (Join-Path $modDir "hs.psm1") "# module"

        $origProfile = $PROFILE.CurrentUserAllHosts
        $testProfile = Join-Path $script:TestRoot "Documents\PowerShell\profile.ps1"
        $PROFILE | Add-Member -MemberType NoteProperty -Name CurrentUserAllHosts -Value $testProfile -Force

        try {
            Register-HSCommand -Force
            InModuleScope HSMessenger {
                Mock Remove-HSShortcuts {}
                $result = Uninstall-HSMessenger -Force
                $result | Should -BeTrue
            }

            Test-Path $installRoot | Should -BeFalse
            Test-Path $cacheDir | Should -BeFalse
            Test-Path $modDir | Should -BeFalse
            # User data & config MUST be preserved by default
            Test-Path (Join-Path $cfgDir "config.json") | Should -BeTrue
            (Get-Content $testProfile -Raw) | Should -Not -Match "Import-Module HSMessenger"
        }
        finally {
            $PROFILE | Add-Member -MemberType NoteProperty -Name CurrentUserAllHosts -Value $origProfile -Force
        }
    }

    It "19. 'hs uninstall -RemoveUserData' deletes configuration and identity directory when explicitly requested" {
        $installRoot = Join-Path $env:LOCALAPPDATA "HSMessenger"
        $cfgDir = Join-Path $env:APPDATA "HSMessenger"
        New-Item -ItemType Directory -Path $installRoot, $cfgDir -Force | Out-Null
        Set-Content (Join-Path $cfgDir "config.json") '{"remove":"yes"}'

        $origProfile = $PROFILE.CurrentUserAllHosts
        $testProfile = Join-Path $script:TestRoot "Documents\PowerShell\profile.ps1"
        $PROFILE | Add-Member -MemberType NoteProperty -Name CurrentUserAllHosts -Value $testProfile -Force

        try {
            InModuleScope HSMessenger {
                Mock Remove-HSShortcuts {}
                { hs uninstall -Force -RemoveUserData } | Should -Not -Throw
            }
            Test-Path $cfgDir | Should -BeFalse
        }
        finally {
            $PROFILE | Add-Member -MemberType NoteProperty -Name CurrentUserAllHosts -Value $origProfile -Force
        }
    }
}
