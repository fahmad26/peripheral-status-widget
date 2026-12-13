# Sets up Peripheral Status for the current Windows user:
#   1. starts it automatically when you sign in to Windows,
#   2. adds "Peripheral Status" to the Start menu,
#   3. starts it now.
# Undo: right-click the tray icon and untick "Start with Windows", and delete the Start menu shortcut.

# Next to this script (release zip), or in App\ (built from source).
$exe = Join-Path $PSScriptRoot 'PeripheralStatus.exe'
if (-not (Test-Path $exe)) { $exe = Join-Path $PSScriptRoot 'App\PeripheralStatus.exe' }
if (-not (Test-Path $exe)) { Write-Error "Not found: $exe"; exit 1 }

# 1. Auto-start at sign-in (same entry as the tray menu's "Start with Windows").
#    The app was called "Battery Widget" up to v1.0: drop that entry so only one starts.
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
Remove-ItemProperty -Path $run -Name 'BatteryWidget' -ErrorAction SilentlyContinue
New-ItemProperty -Path $run -Name 'PeripheralStatus' -Value "`"$exe`"" -PropertyType String -Force | Out-Null
Write-Host "Auto-start: on"

# 2. Start menu shortcut (and remove the old "Battery Widget" one)
$programs = [Environment]::GetFolderPath('Programs')
Remove-Item (Join-Path $programs 'Battery Widget.lnk') -ErrorAction SilentlyContinue
$lnk = Join-Path $programs 'Peripheral Status.lnk'
$shell = New-Object -ComObject WScript.Shell
$s = $shell.CreateShortcut($lnk)
$s.TargetPath = $exe
$s.WorkingDirectory = Split-Path $exe
$s.Description = 'Battery and connection of your devices'
$s.Save()
Write-Host "Start menu shortcut: $lnk"

# 3. Start it now (if it is already running, this just shows the widget)
Start-Process $exe
Write-Host "Peripheral Status started."
