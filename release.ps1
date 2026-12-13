# Builds a release zip for GitHub Releases: dist\PeripheralStatus-v<version>.zip
# holding PeripheralStatus.exe, devices.json, install.ps1 and README.md.
# Then: git tag -a v<version>, push the tag, and gh release create v<version> <zip> --verify-tag (see README).
# Installed widgets see it within a day ("Update available" in the tray menu).

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
[xml]$proj = Get-Content (Join-Path $root 'PeripheralStatus\PeripheralStatus.csproj')
$version = ($proj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
$short = ($version -replace '\.0$', '')
$out = Join-Path $root 'dist\build'
$zip = Join-Path $root "dist\PeripheralStatus-v$short.zip"

Remove-Item -Recurse -Force (Join-Path $root 'dist') -ErrorAction SilentlyContinue
Push-Location (Join-Path $root 'PeripheralStatus')
try {
    dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true -o $out -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
} finally { Pop-Location }

# The exe is shared publicly: make sure no local path or user name ended up in it.
$bytes = [IO.File]::ReadAllBytes((Join-Path $out 'PeripheralStatus.exe'))
$text = [Text.Encoding]::ASCII.GetString($bytes) + [Text.Encoding]::Unicode.GetString($bytes)
# (The public repository address is expected: the update check uses it.)
$text = $text.Replace('github.com/fahmad26/peripheral-status-widget', '').Replace('repos/fahmad26/peripheral-status-widget', '')
foreach ($word in @($env:USERNAME, (Split-Path $root -Leaf), 'C:\Users\')) {
    if ($word -and $text.Contains($word)) { throw "Release exe contains '$word': not publishing it." }
}

$stage = Join-Path $root 'dist\stage'
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item (Join-Path $out 'PeripheralStatus.exe'), (Join-Path $out 'devices.json'), (Join-Path $root 'install.ps1'), (Join-Path $root 'README.md') $stage
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
Write-Host "Release v$short ready: $zip"
