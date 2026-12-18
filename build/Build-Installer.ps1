<#
.SYNOPSIS
    Builds the installer, out\installer\vcom-setup-<version>.exe, with Inno Setup 6 (winget install
    JRSoftware.InnoSetup). Run Publish-Programs.ps1 first: the installer packs its programs and the signed driver
    package in out\Release\package.

.PARAMETER Thumbprint
    SHA-1 thumbprint of the code-signing certificate, as for Sign-Files.ps1. Signs the installer and the uninstaller it
    writes. Without it, neither is signed.

.PARAMETER TimestampUrl
    RFC 3161 time-stamping service. Pass '' to skip.

.PARAMETER Certificate
    A test certificate (vcom-test-signing.cer) for the installer to install and offer to trust. Leave it out when the
    programs are signed with a publicly trusted certificate.
#>
param(
    [string] $Thumbprint,
    [string] $TimestampUrl = 'http://timestamp.digicert.com',
    [string] $Certificate
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 isn''t installed. Install it with: winget install JRSoftware.InnoSetup' }

[xml]$props = Get-Content "$root\Directory.Build.props"
$version = $props.SelectSingleNode('/Project/PropertyGroup/VersionPrefix').InnerText
$bridge = "$root\out\publish\vcombridge\vcombridge.exe"
if (-not (Test-Path $bridge)) { throw "$bridge is missing: run Publish-Programs.ps1 first." }
$fileVersion = (Get-Item $bridge).VersionInfo.FileVersion

$arguments = @("/DVersion=$version", "/DFileVersion=$fileVersion", "/DRoot=$root")
if ($Certificate) { $arguments += "/DCertificate=$((Resolve-Path $Certificate).Path)" }
if ($Thumbprint) {
    # Inno Setup replaces $q with a quote and $f with the quoted file to sign.
    $signtool = (& "$PSScriptRoot\Kit.ps1").SignTool
    $sign = "`$q$signtool`$q sign /fd sha256 /sha1 $Thumbprint"
    if ($TimestampUrl) { $sign += " /tr $TimestampUrl /td sha256" }
    $arguments += "/Svcom=$sign `$f", '/DSign'
}

& $iscc /Q @arguments "$root\installer\vcom.iss"
if ($LASTEXITCODE -ne 0) { throw 'Building the installer failed.' }
Get-Item "$root\out\installer\vcom-setup-$version.exe"
