# Uninstall-Nuke.ps1 - removes the scheduled task and the desktop shortcut.
# Run as administrator. Does NOT delete Nuke.exe or any of your folders.
$ErrorActionPreference = 'SilentlyContinue'
$TaskName = 'Nuke'

Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
Write-Host "Removed scheduled task '$TaskName' (if it existed)."

$lnk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Nuke.lnk'
if (Test-Path $lnk) { Remove-Item $lnk -Force; Write-Host "Removed shortcut: $lnk" }

Write-Host "Done. Nuke.exe and your folders were left untouched."
