#Requires -Version 5.1
<#
.SYNOPSIS
    Install winkit from a local release archive or directly from GitHub Releases.

.PARAMETER Repo
    GitHub repository in 'owner/name' format. Defaults to $env:WINKIT_REPO or 'techstay/winkit'.

.PARAMETER Version
    Release tag to install (e.g. 'v0.1.0') or 'latest'. Defaults to 'latest'.

.PARAMETER InstallDir
    Target directory for winkit.exe. Defaults to '$HOME\.local\bin'.

.PARAMETER NoModifyPath
    Skip adding InstallDir to the user's persistent PATH environment variable.
#>
[CmdletBinding()]
param(
    [string]$Repo = $(if ($env:WINKIT_REPO) { $env:WINKIT_REPO } else { "techstay/winkit" }),
    [string]$Version = $(if ($env:WINKIT_VERSION) { $env:WINKIT_VERSION } else { "latest" }),
    [string]$InstallDir = $(if ($env:WINKIT_INSTALL_DIR) { $env:WINKIT_INSTALL_DIR } else { Join-Path $HOME ".local\bin" }),
    [switch]$NoModifyPath
)

$ErrorActionPreference = "Stop"

function Get-HostArch {
    $raw = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
    switch ($raw) {
        "arm64" { return "arm64" }
        "x64"   { return "x64" }
        default {
            if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64") { return "arm64" }
            return "x64"
        }
    }
}

function Add-ToUserPath([string]$Dir) {
    $resolved = [System.IO.Path]::GetFullPath($Dir).TrimEnd('\')
    # Read and write directly through the registry with DoNotExpandEnvironmentNames
    # so REG_EXPAND_SZ entries such as %USERPROFILE%\bin are preserved intact.
    $envKey = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey("Environment", $true)
    try {
        $rawPath = $envKey.GetValue("Path", "", [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
        $kind = [Microsoft.Win32.RegistryValueKind]::ExpandString
        if ($envKey.GetValueNames() -contains "Path") {
            $kind = $envKey.GetValueKind("Path")
        }

        $entries = @()
        if (-not [string]::IsNullOrWhiteSpace($rawPath)) {
            $entries = $rawPath -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
        }

        $alreadyPresent = $false
        foreach ($entry in $entries) {
            $expanded = [Environment]::ExpandEnvironmentVariables($entry).TrimEnd('\')
            if ($expanded -ieq $resolved) {
                $alreadyPresent = $true
                break
            }
        }

        if (-not $alreadyPresent) {
            $newPath = (@($entries) + $resolved) -join ';'
            $envKey.SetValue("Path", $newPath, $kind)
            # Broadcast WM_SETTINGCHANGE so running shells and launchers pick up the updated PATH.
            $exe = Join-Path $Dir "winkit.exe"
            if (Test-Path -LiteralPath $exe) {
                & $exe sys refresh -q 2>$null | Out-Null
            }
            Write-Host "Added '$resolved' to User PATH." -ForegroundColor Green
        }
    } finally {
        if ($null -ne $envKey) { $envKey.Dispose() }
    }

    if (($env:Path -split ';' | ForEach-Object { $_.TrimEnd('\') }) -notcontains $resolved) {
        $env:Path = "$resolved;$env:Path"
    }
}

New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
$destExe = Join-Path $InstallDir "winkit.exe"

# If invoked from an extracted release archive containing winkit.exe alongside install.ps1,
# install that local binary directly without hitting the network.
$localExe = if ($PSScriptRoot) { Join-Path $PSScriptRoot "winkit.exe" } else { $null }
if ($localExe -and (Test-Path -LiteralPath $localExe) -and (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot "WinKit.sln")))) {
    Copy-Item -LiteralPath $localExe -Destination $destExe -Force
    Write-Host "Installed winkit from local package to '$destExe'." -ForegroundColor Green
} else {
    $arch = Get-HostArch
    $assetName = "winkit-windows-$arch.zip"
    $baseUrl = if ($Version -eq "latest") {
        "https://github.com/$Repo/releases/latest/download"
    } else {
        "https://github.com/$Repo/releases/download/$Version"
    }

    $zipUrl = "$baseUrl/$assetName"
    $shaUrl = "$zipUrl.sha256"

    $tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("winkit-install-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

    try {
        $zipPath = Join-Path $tmpDir $assetName
        $shaPath = Join-Path $tmpDir "$assetName.sha256"

        Write-Host "Downloading $zipUrl ..." -ForegroundColor Cyan
        Invoke-WebRequest -Uri $zipUrl -OutFile $zipPath -UseBasicParsing

        Invoke-WebRequest -Uri $shaUrl -OutFile $shaPath -UseBasicParsing
        $expectedHash = ((Get-Content -LiteralPath $shaPath -Raw).Trim() -split '\s+')[0].ToLowerInvariant()
        if ($expectedHash -notmatch '^[0-9a-f]{64}$') {
            throw "Invalid or empty SHA-256 checksum file fetched from $shaUrl."
        }
        $actualHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($expectedHash -ne $actualHash) {
            throw "SHA-256 mismatch for $assetName (expected $expectedHash, got $actualHash)."
        }
        Write-Host "Verified SHA-256 checksum ($actualHash)." -ForegroundColor DarkGray

        $extractDir = Join-Path $tmpDir "extracted"
        Expand-Archive -LiteralPath $zipPath -DestinationPath $extractDir -Force

        $extractedExe = Get-ChildItem -Path $extractDir -Filter "winkit.exe" -Recurse | Select-Object -First 1
        if (-not $extractedExe) {
            throw "winkit.exe was not found inside downloaded archive."
        }

        Copy-Item -LiteralPath $extractedExe.FullName -Destination $destExe -Force
        Write-Host "Installed winkit to '$destExe'." -ForegroundColor Green
    } finally {
        Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if (-not $NoModifyPath) {
    Add-ToUserPath -Dir $InstallDir
}

Write-Host "Done! Run 'winkit doctor' to verify." -ForegroundColor Cyan
