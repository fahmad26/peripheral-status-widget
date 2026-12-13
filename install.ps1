# Sets up Battery Widget for the current Windows user:
#   1. starts it automatically when you sign in to Windows,
#   2. adds "Battery Widget" to the Start menu,
#   3. starts it now.
# Undo: right-click the tray icon and untick "Start with Windows", and delete the Start menu shortcut.

# Next to this script (release zip), or in App\ (built from source).
$exe = Join-Path $PSScriptRoot 'BatteryWidget.exe'
if (-not (Test-Path $exe)) { $exe = Join-Path $PSScriptRoot 'App\BatteryWidget.exe' }
if (-not (Test-Path $exe)) { Write-Error "Not found: $exe"; exit 1 }

# 1. Auto-start at sign-in (same entry as the tray menu's "Start with Windows")
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
New-ItemProperty -Path $run -Name 'BatteryWidget' -Value "`"$exe`"" -PropertyType String -Force | Out-Null
Write-Host "Auto-start: on"

# 2. Start menu shortcut
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Battery Widget.lnk'
$shell = New-Object -ComObject WScript.Shell
$s = $shell.CreateShortcut($lnk)
$s.TargetPath = $exe
$s.WorkingDirectory = Split-Path $exe
$s.Description = 'Battery level of wireless devices'
$s.Save()
Write-Host "Start menu shortcut: $lnk"

# 3. Start it now (if it is already running, this just shows the widget)
Start-Process $exe
Write-Host "Battery Widget started."
