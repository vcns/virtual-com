<#
.SYNOPSIS
    Installs out\installer\vcom-setup-<version>.exe silently and checks what it installed, installs it again over
    itself as an update does, then uninstalls it and checks it's gone. For CI runners only: it changes Program Files,
    the driver store and, with a test certificate, this PC's trusted certificates. Logs go to out\installer\logs.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$setup = Get-ChildItem "$root\out\installer\vcom-setup-*.exe" | Select-Object -First 1
if (-not $setup) { throw 'There''s no installer in out\installer: run Build-Installer.ps1 first.' }
$app = "$env:ProgramFiles\VCNS\virtual-com"
$uninstallKey = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{66E9601D-73D1-478B-AC6E-1163C4E86CF9}_is1'
$logs = New-Item -ItemType Directory "$root\out\installer\logs" -Force

# Waits for setup itself only: Start-Process -Wait would also wait for the bridge that setup starts, which keeps running.
function Invoke-Silently([string] $Program, [string] $Log) {
    $process = Start-Process $Program -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$Log`"" -PassThru
    $null = $process.Handle  # keeps the exit code available after it exits
    if (-not $process.WaitForExit(600000)) { throw "$(Split-Path $Program -Leaf) was still running after 10 minutes; see $Log." }
    if ($process.ExitCode -ne 0) { throw "$(Split-Path $Program -Leaf) exited with code $($process.ExitCode); see $Log." }
}

Write-Host "Installing $($setup.Name)"
Invoke-Silently $setup.FullName "$logs\install.log"

$expected = (Get-Item "$root\out\publish\vcombridge\vcombridge.exe").VersionInfo.FileVersion
foreach ($file in 'vcombridge.exe', 'vcomctl.exe', 'driver\vcnsvcom.inf', 'driver\vcnsvcom.dll', 'driver\vcnsvcom.cat', 'LICENSE.txt', 'NOTICE.txt') {
    if (-not (Test-Path "$app\$file")) { throw "$app\$file wasn't installed." }
}
$installed = (Get-Item "$app\vcombridge.exe").VersionInfo.FileVersion
if ($installed -ne $expected) { throw "The installed bridge is version $installed, not $expected." }
$location = (Get-ItemProperty $uninstallKey).InstallLocation
if ($location.TrimEnd('\') -ne $app) { throw "The uninstall entry says the program is in $location, not $app." }
if (-not (Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\VCNS Virtual COM Bridge.lnk")) { throw 'There''s no Start menu shortcut.' }
if (Test-Path "$app\vcom-test-signing.cer") {
    $thumbprint = (Get-PfxCertificate "$app\vcom-test-signing.cer").Thumbprint
    foreach ($store in 'Root', 'TrustedPublisher') {
        if (-not (Get-ChildItem "Cert:\LocalMachine\$store" | Where-Object Thumbprint -eq $thumbprint)) { throw "The test certificate isn't in LocalMachine\$store." }
    }
}
if (-not (Select-String "$logs\install.log" -Pattern 'vcomctl\.exe install-driver .*: exit code 0' -Quiet)) {
    throw "Setup didn't install the driver package; see $logs\install.log."
}
& "$app\vcomctl.exe" list
if ($LASTEXITCODE -ne 0) { throw "The installed vcomctl failed (exit code $LASTEXITCODE)." }

# A stand-in for a running bridge: setup must signal its exit event before replacing the files.
Write-Host 'Installing again over it, as an update does'
$bridge = Start-Process pwsh -PassThru -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command',
    '$e = [Threading.EventWaitHandle]::new($false, ''AutoReset'', ''Local\VcnsVirtualComBridge.Exit''); exit [int](-not $e.WaitOne(120000))'
$null = $bridge.Handle
Start-Sleep -Seconds 3
Invoke-Silently $setup.FullName "$logs\update.log"
if (-not $bridge.WaitForExit(10000) -or $bridge.ExitCode -ne 0) { throw "Setup didn't ask the running bridge to exit; see $logs\update.log." }
# Because a bridge was running, setup starts the new one, if this runner's session can show it.
Start-Sleep -Seconds 5
$started = Get-Process vcombridge -ErrorAction SilentlyContinue | Where-Object Path -eq "$app\vcombridge.exe"
if ($started) { Write-Host "The bridge was started again (process $($started.Id))." }
else { Write-Host 'The bridge wasn''t started again; this runner may have no desktop for it.' }

Write-Host 'Uninstalling'
Invoke-Silently "$app\unins000.exe" "$logs\uninstall.log"
# The uninstaller hands over to a copy of itself in the temp folder and returns at once.
$deadline = (Get-Date).AddMinutes(2)
while ((Test-Path $uninstallKey) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }
if (Test-Path $uninstallKey) { throw "Uninstalling didn't finish within 2 minutes; see $logs\uninstall.log." }
if (Test-Path "$app\vcombridge.exe") { throw "$app\vcombridge.exe is still there; see $logs\uninstall.log." }
if (Get-Process vcombridge -ErrorAction SilentlyContinue | Where-Object Path -eq "$app\vcombridge.exe") { throw 'The bridge is still running after uninstalling.' }
Write-Host 'Install, update and uninstall all worked.'
