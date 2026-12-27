#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Installs missing Windows x64 NativeAOT build prerequisites for MSUOClient.
.DESCRIPTION
    Requires internet access and an elevated 64-bit PowerShell.
    Installs the final .NET 9 SDK (9.0.321) and, only if needed, the
    Visual Studio 2022 C++ Build Tools workload with recommended components.
    Downloads only from official Microsoft URLs and validates downloads.
    Re-running this script skips already available prerequisites.
    No automatic reboot, global execution-policy change, or application build.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

if ($env:OS -ne 'Windows_NT' -or
    -not [Environment]::Is64BitOperatingSystem -or
    -not [Environment]::Is64BitProcess -or
    $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
    throw 'Run this script in 64-bit PowerShell on Windows x64.'
}

# .NET 9 is kept deliberately for compatibility with the tested ABI project.
$SdkVersion = '9.0.321'
$SdkUrl = 'https://builds.dotnet.microsoft.com/dotnet/Sdk/9.0.321/dotnet-sdk-9.0.321-win-x64.exe'
$SdkSha512 = '07d284b07fb49f6546894974f09b560b87b10373fc5b5105e4746fdc536203d57fb88230a2e783242c1d4f83cd70a92cd94460841813ada2b84a1e433ab1dcc4'
$BuildToolsUrl = 'https://aka.ms/vs/17/release/vs_buildtools.exe'
$ProgramFilesX86 = ${env:ProgramFiles(x86)}
$DotnetRoot = Join-Path $env:ProgramFiles 'dotnet'
$DotnetExe = Join-Path $DotnetRoot 'dotnet.exe'
$VsWhere = Join-Path $ProgramFilesX86 'Microsoft Visual Studio\Installer\vswhere.exe'
$RebootRequired = $false
$TempDir = Join-Path ([System.IO.Path]::GetTempPath()) ('msuo-prereqs-' + [Guid]::NewGuid().ToString('N'))

function Test-DotnetSdk {
    if (-not (Test-Path -LiteralPath $DotnetExe -PathType Leaf)) {
        return $false
    }

    $sdkList = & $DotnetExe --list-sdks
    if ($LASTEXITCODE -ne 0) { return $false }

    return [bool]($sdkList -match ('^' + [regex]::Escape($SdkVersion) + '\s+\['))
}

function Test-WindowsSdk {
    $roots = @(Join-Path $ProgramFilesX86 'Windows Kits\10')
    foreach ($key in @(
        'HKLM:\SOFTWARE\Microsoft\Windows Kits\Installed Roots',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots'
    )) {
        $item = Get-ItemProperty -LiteralPath $key -Name KitsRoot10 -ErrorAction SilentlyContinue
        if ($item -and $item.KitsRoot10) { $roots += [string]$item.KitsRoot10 }
    }

    foreach ($root in ($roots | Select-Object -Unique)) {
        $libRoot = Join-Path $root 'Lib'
        if (-not (Test-Path -LiteralPath $libRoot -PathType Container)) { continue }
        foreach ($version in (Get-ChildItem -LiteralPath $libRoot -Directory)) {
            $includeRoot = Join-Path (Join-Path $root 'Include') $version.Name
            if ((Test-Path -LiteralPath (Join-Path $version.FullName 'um\x64\kernel32.lib') -PathType Leaf) -and
                (Test-Path -LiteralPath (Join-Path $version.FullName 'ucrt\x64\ucrt.lib') -PathType Leaf) -and
                (Test-Path -LiteralPath (Join-Path $includeRoot 'um\Windows.h') -PathType Leaf) -and
                (Test-Path -LiteralPath (Join-Path $includeRoot 'ucrt\stdio.h') -PathType Leaf)) {
                return $true
            }
        }
    }
    return $false
}

function Test-CppBuildTools {
    if (-not (Test-Path -LiteralPath $VsWhere -PathType Leaf)) { return $false }

    $instances = @(& $VsWhere -products '*' -version '[17.0,)' `
        -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
        -property installationPath)
    if ($LASTEXITCODE -ne 0) { return $false }

    foreach ($instance in $instances) {
        if ([string]::IsNullOrWhiteSpace($instance)) { continue }
        $toolRoot = Join-Path $instance 'VC\Tools\MSVC'
        if (-not (Test-Path -LiteralPath $toolRoot -PathType Container)) { continue }

        foreach ($toolset in (Get-ChildItem -LiteralPath $toolRoot -Directory)) {
            $bin = Join-Path $toolset.FullName 'bin\Hostx64\x64'
            if ((Test-Path -LiteralPath (Join-Path $bin 'cl.exe') -PathType Leaf) -and
                (Test-Path -LiteralPath (Join-Path $bin 'link.exe') -PathType Leaf) -and
                (Test-Path -LiteralPath (Join-Path $bin 'lib.exe') -PathType Leaf) -and
                (Test-WindowsSdk)) {
                return $true
            }
        }
    }

    return $false
}

function Get-MicrosoftInstaller {
    param(
        [Parameter(Mandatory = $true)][string]$Url,
        [Parameter(Mandatory = $true)][string]$Destination,
        [string]$ExpectedSha512
    )

    Write-Host "Downloading $Url..."
    Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $Destination

    if ($ExpectedSha512) {
        $actual = (Get-FileHash -LiteralPath $Destination -Algorithm SHA512).Hash
        if ($actual -ne $ExpectedSha512) {
            throw "SHA-512 verification failed for $Destination. Installation cancelled."
        }
    }

    $signature = Get-AuthenticodeSignature -LiteralPath $Destination
    if ($signature.Status -ne 'Valid' -or -not $signature.SignerCertificate) {
        throw "Authenticode validation failed: $Destination ($($signature.Status))."
    }

    # The pinned SDK is already authenticated by its exact SHA-512 digest.
    # Require a valid Authenticode signature as well, but do not assume one
    # particular certificate subject or signing certificate rotation.
    # For unpinned downloads, additionally verify the Microsoft publisher
    # by its authenticated CN or organization field (not a substring).
    if (-not $ExpectedSha512) {
        $subjectFields = $signature.SignerCertificate.SubjectName.Decode(
            [System.Security.Cryptography.X509Certificates.X500DistinguishedNameFlags]::UseNewLines
        ) -split '\r?\n'
        $publisher = $subjectFields | Where-Object {
            $_ -match '^\s*(CN|O)\s*=\s*"?Microsoft Corporation"?\s*$'
        }
        if (-not $publisher) {
            throw "Unexpected installer publisher: $($signature.SignerCertificate.Subject)"
        }
    }
    Write-Host "[OK] Verified installer: $($signature.SignerCertificate.Subject)"
}

function Invoke-VerifiedInstaller {
    param(
        [Parameter(Mandatory = $true)][string]$Installer,
        [Parameter(Mandatory = $true)][string[]]$InstallerArguments
    )

    $process = Start-Process -FilePath $Installer -ArgumentList $InstallerArguments -Wait -PassThru
    switch ($process.ExitCode) {
        0 { return }
        3010 {
            $script:RebootRequired = $true
            Write-Warning 'Installation completed but a restart is required.'
            return
        }
        1641 {
            $script:RebootRequired = $true
            Write-Warning 'Installer reported a restart requirement.'
            return
        }
        default {
            throw "Installer failed with exit code $($process.ExitCode): $Installer"
        }
    }
}

try {
    New-Item -ItemType Directory -Path $TempDir | Out-Null
    # Ensure TLS 1.2 support in Windows PowerShell 5.1 without disabling other protocols.
    [Net.ServicePointManager]::SecurityProtocol =
        [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

    Write-Warning '.NET 9 is end-of-support; SDK 9.0.321 is installed only to match the verified MSUOClient v1 build.'

    if (Test-DotnetSdk) {
        Write-Host "[OK] .NET SDK $SdkVersion is already installed."
    } else {
        $installer = Join-Path $TempDir 'dotnet-sdk-win-x64.exe'
        Get-MicrosoftInstaller -Url $SdkUrl -Destination $installer -ExpectedSha512 $SdkSha512
        Write-Host "Installing .NET SDK $SdkVersion..."
        Invoke-VerifiedInstaller -Installer $installer -InstallerArguments @('/install', '/quiet', '/norestart')

        if (-not (Test-DotnetSdk) -and -not $RebootRequired) {
            throw ".NET SDK $SdkVersion not detected after installation."
        }
    }

    if ($RebootRequired) {
        Write-Warning 'Restart Windows and rerun install-prerequisites.ps1 before installing any remaining tools.'
        exit 3010
    }

    if (Test-CppBuildTools) {
        Write-Host '[OK] MSVC x64 compiler/linker and Windows SDK are already installed.'
    } else {
        $installer = Join-Path $TempDir 'vs_buildtools.exe'
        Get-MicrosoftInstaller -Url $BuildToolsUrl -Destination $installer

        # Modify an existing VS 2022 Build Tools instance if present;
        # do not modify a full Visual Studio IDE installation.
        $existing = @()
        if (Test-Path -LiteralPath $VsWhere -PathType Leaf) {
            $existing = @(& $VsWhere -latest -products Microsoft.VisualStudio.Product.BuildTools `
                -version '[17.0,18.0)' -property installationPath)
            if ($LASTEXITCODE -ne 0) { throw 'vswhere failed.' }
        }

        $arguments = @()
        if ($existing.Count -gt 0 -and -not [string]::IsNullOrWhiteSpace($existing[0])) {
            $installPath = $existing[0].Trim()
            $arguments += 'modify'
            Write-Host "Adding the C++ workload to existing Build Tools: $installPath"
        } else {
            $installPath = Join-Path $ProgramFilesX86 'Microsoft Visual Studio\2022\BuildTools'
            Write-Host "Installing Visual Studio 2022 Build Tools: $installPath"
        }

        # Start-Process joins arguments; quote the install path explicitly for spaces.
        $arguments += @(
            '--installPath', ('"' + $installPath + '"'),
            '--add', 'Microsoft.VisualStudio.Workload.VCTools',
            '--includeRecommended', '--passive', '--wait', '--norestart'
        )

        Invoke-VerifiedInstaller -Installer $installer -InstallerArguments $arguments

        if (-not (Test-CppBuildTools) -and -not $RebootRequired) {
            throw 'C++ x64 compiler/linker or Windows SDK is missing after installation. Check the Visual Studio Installer logs.'
        }
    }

    # Make the newly installed x64 dotnet visible in this PowerShell session.
    if (Test-Path -LiteralPath $DotnetExe -PathType Leaf) {
        if (-not (($env:Path -split ';') -contains $DotnetRoot)) {
            $env:Path = "$DotnetRoot;$env:Path"
        }
    }

    if ($RebootRequired) {
        Write-Warning 'Restart Windows, rerun install-prerequisites.ps1 to verify, then run build-windows.ps1.'
        exit 3010
    }

    if (-not (Test-DotnetSdk) -or -not (Test-CppBuildTools)) {
        throw 'Final prerequisite verification failed.'
    }

    Write-Host '[OK] All Windows x64 NativeAOT build prerequisites are verified.' -ForegroundColor Green
    Write-Host 'Next: .\build-windows.ps1'
} finally {
    if (Test-Path -LiteralPath $TempDir) {
        Remove-Item -LiteralPath $TempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
