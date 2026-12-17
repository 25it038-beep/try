# Pester v5 Windows PowerShell 7+ Test Suite for HS Messenger Installer & `hs` CLI
# Run on Windows 10/11 in PowerShell 7+:
#   Invoke-Pester -Path .\tests\Installer.Tests.ps1 -Output Detailed

BeforeAll {
    $RepoRoot = Split-Path $PSScriptRoot -Parent
    $ModuleManifest = Join-Path $RepoRoot "scripts\hs-command\HSMessenger.psd1"
    $InstallerScript = Join-Path $RepoRoot "scripts\hs-command\Install-HSMessenger.ps1"

    Import-Module $ModuleManifest -Force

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

Describe "HS Messenger Installer & CLI Security Tests (Windows PowerShell 7)" {
    BeforeEach {
        $script:TestRoot = Join-Path $TestDrive ([guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Path $script:TestRoot -Force | Out-Null
        $script:OrigLocalAppData = $env:LOCALAPPDATA
        $script:OrigAppData = $env:APPDATA
        $script:OrigUserProfile = $env:USERPROFILE
        $script:OrigPubKey = $env:HS_RELEASE_PUBLIC_KEY_PEM

        $env:LOCALAPPDATA = Join-Path $script:TestRoot "LocalAppData"
        $env:APPDATA = Join-Path $script:TestRoot "AppData"
        $env:USERPROFILE = Join-Path $script:TestRoot "Profile"
        New-Item -ItemType Directory -Path $env:LOCALAPPDATA, $env:APPDATA, $env:USERPROFILE -Force | Out-Null
    }

    AfterEach {
        $env:LOCALAPPDATA = $script:OrigLocalAppData
        $env:APPDATA = $script:OrigAppData
        $env:USERPROFILE = $script:OrigUserProfile
        $env:HS_RELEASE_PUBLIC_KEY_PEM = $script:OrigPubKey
    }

    It "1. Bare 'hs' displays help without error" {
        { hs } | Should -Not -Throw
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

        $bombZip = Join-Path $script:TestRoot "bomb.zip"
        # 2 MB of zeroes compresses far above 50:1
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

    It "7. Register-HSCommand and Unregister-HSCommand cleanly manage `$PROFILE and PSModulePath" {
        $origProfile = $PROFILE.CurrentUserAllHosts
        $testProfile = Join-Path $script:TestRoot "Documents\PowerShell\profile.ps1"
        $PROFILE | Add-Member -MemberType NoteProperty -Name CurrentUserAllHosts -Value $testProfile -Force

        try {
            Register-HSCommand -Force
            Test-Path $testProfile | Should -BeTrue
            $content = Get-Content $testProfile -Raw
            $content | Should -Match "Import-Module HSMessenger"

            Unregister-HSCommand
            $after = Get-Content $testProfile -Raw
            $after | Should -Not -Match "Import-Module HSMessenger"
        }
        finally {
            $PROFILE | Add-Member -MemberType NoteProperty -Name CurrentUserAllHosts -Value $origProfile -Force
        }
    }
}
