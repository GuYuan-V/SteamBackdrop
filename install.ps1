param(
    [string]$SteamDir = ""
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root "dist"

if (-not (Test-Path (Join-Path $dist "version.dll"))) {
    Write-Host "dist\version.dll not found, running build.ps1 first..." -ForegroundColor Yellow
    & (Join-Path $root "build.ps1")
}

if ([string]::IsNullOrWhiteSpace($SteamDir)) {
    $SteamDir = (Get-ItemProperty -Path "HKCU:\Software\Valve\Steam" -ErrorAction SilentlyContinue).SteamPath
    if (-not $SteamDir) {
        $SteamDir = (Get-ItemProperty -Path "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam" -ErrorAction SilentlyContinue).InstallPath
    }
}

if (-not $SteamDir -or -not (Test-Path (Join-Path $SteamDir "steam.exe"))) {
    throw "Steam directory not found. Pass -SteamDir 'C:\Path\To\Steam'"
}

$SteamDir = (Resolve-Path $SteamDir).Path
Write-Host "Target Steam Directory: $SteamDir" -ForegroundColor Cyan

$steamProcs = @("steam", "steamwebhelper", "steamerrorreporter", "steamerrorreporter64", "gameoverlayui", "gameoverlayui64")
$running = Get-Process -Name $steamProcs -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Steam is currently running. Stopping Steam gracefully..." -ForegroundColor Yellow
    if (Get-Process -Name "steam" -ErrorAction SilentlyContinue) {
        Start-Process -FilePath (Join-Path $SteamDir "steam.exe") -ArgumentList "-shutdown" -ErrorAction SilentlyContinue
    }
    for ($i = 0; $i -lt 24; $i++) {
        Start-Sleep -Milliseconds 500
        if (-not (Get-Process -Name $steamProcs -ErrorAction SilentlyContinue)) { break }
    }
    $still = Get-Process -Name $steamProcs -ErrorAction SilentlyContinue
    if ($still) {
        $still | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 1
    }
}

Copy-Item -Path (Join-Path $dist "version.dll") -Destination (Join-Path $SteamDir "version.dll") -Force

$dstTheme = Join-Path $SteamDir "steam_mh"
New-Item -ItemType Directory -Force -Path $dstTheme, (Join-Path $dstTheme "backgrounds"), (Join-Path $dstTheme "packs"), (Join-Path $dstTheme "loader") | Out-Null

# Keep a clean copy of version.dll in steam_mh\loader so ConfigTool can switch modes offline anytime
Copy-Item -Path (Join-Path $dist "version.dll") -Destination (Join-Path $dstTheme "loader\version.dll") -Force

# Preserve existing user config.json / custom.css / active.json / packs if already installed
foreach ($file in @("theme.css", "theme_runtime.js", "static_bootstrap.js", "ConfigTool.exe")) {
    Copy-Item -Path (Join-Path $dist "steam_mh\$file") -Destination (Join-Path $dstTheme $file) -Force
}
foreach ($userFile in @("config.json", "custom.css")) {
    $dstFile = Join-Path $dstTheme $userFile
    if (-not (Test-Path $dstFile)) {
        Copy-Item -Path (Join-Path $dist "steam_mh\$userFile") -Destination $dstFile -Force
    }
}
Copy-Item -Path (Join-Path $dist "steam_mh\backgrounds\*") -Destination (Join-Path $dstTheme "backgrounds") -Force

Write-Host "`nInstalled SteamBackdrop into $SteamDir successfully!" -ForegroundColor Green
Write-Host "Now launch Steam normally (no background app needed)." -ForegroundColor Green
