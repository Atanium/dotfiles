# Install-Nuke.ps1
# Registers a Scheduled Task that runs Nuke.exe elevated with NO UAC prompt,
# and puts a desktop shortcut that triggers it. Run this ONCE as administrator.
#
#   Right-click this file  ->  Run with PowerShell (as administrator)
#   or from an elevated prompt:  powershell -ExecutionPolicy Bypass -File Install-Nuke.ps1

$ErrorActionPreference = 'Stop'
$TaskName = 'Nuke'

# Must be elevated to register a highest-privilege task.
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
         ).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    Write-Host "This installer must be run as administrator." -ForegroundColor Red
    Write-Host "Right-click it and choose 'Run as administrator', then try again."
    exit 1
}

# Nuke.exe is expected next to this script.
$exe = Join-Path $PSScriptRoot 'Nuke.exe'
if (-not (Test-Path $exe)) { throw "Nuke.exe not found next to this script: $exe" }
if ($exe -like "*\AppData\Local\Temp\*" -or $exe -like "*scratch-workspaces*") {
    Write-Host "WARNING: Nuke.exe is in a temporary folder. The task will break when that folder is removed." -ForegroundColor Yellow
    Write-Host "Move Nuke.exe + targets.txt to a permanent folder and run this installer from there." -ForegroundColor Yellow
}

# --- Scheduled task: run on demand only (no trigger), elevated ---
$action    = New-ScheduledTaskAction -Execute $exe -WorkingDirectory $PSScriptRoot
$principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Highest
$settings  = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Hours 1)
Register-ScheduledTask -TaskName $TaskName -Action $action -Principal $principal -Settings $settings -Force | Out-Null
Write-Host "Registered scheduled task '$TaskName' (runs elevated, no prompt)." -ForegroundColor Green

# --- Desktop shortcut that triggers the task ---
$desktop  = [Environment]::GetFolderPath('Desktop')
$lnkPath  = Join-Path $desktop 'Nuke.lnk'
$wsh = New-Object -ComObject WScript.Shell
$lnk = $wsh.CreateShortcut($lnkPath)
$lnk.TargetPath  = "$env:SystemRoot\System32\schtasks.exe"
$lnk.Arguments   = "/run /tn `"$TaskName`""
$lnk.IconLocation = "$env:SystemRoot\System32\shell32.dll,131"  # a red X-ish icon
$lnk.WindowStyle = 7                                            # minimized, no lingering console
$lnk.Description = "Instantly delete the folders in targets.txt"
$lnk.Save()
Write-Host "Created shortcut: $lnkPath" -ForegroundColor Green

Write-Host ""
Write-Host "Done. Double-click the 'Nuke' shortcut on your desktop to delete everything in targets.txt instantly, elevated, with no prompt." -ForegroundColor Cyan
Write-Host "To trigger from a command line instead:  schtasks /run /tn $TaskName"
