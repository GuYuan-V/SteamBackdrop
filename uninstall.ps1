param(
    [string]$SteamDir = ""
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($SteamDir)) {
    $SteamDir = (Get-ItemProperty -Path "HKCU:\Software\Valve\Steam" -ErrorAction SilentlyContinue).SteamPath
    if (-not $SteamDir) {
        $SteamDir = (Get-ItemProperty -Path "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam" -ErrorAction SilentlyContinue).InstallPath
    }
}
if (-not $SteamDir -or -not (Test-Path $SteamDir)) {
    throw "Steam directory not found."
}

$steamProcs = @("steam", "steamwebhelper", "steamerrorreporter", "steamerrorreporter64", "gameoverlayui", "gameoverlayui64")
$running = Get-Process -Name $steamProcs -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Stopping Steam before uninstalling..." -ForegroundColor Yellow
    if (Get-Process -Name "steam" -ErrorAction SilentlyContinue) {
        Start-Process -FilePath (Join-Path $SteamDir "steam.exe") -ArgumentList "-shutdown" -ErrorAction SilentlyContinue
    }
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 500
        if (-not (Get-Process -Name $steamProcs -ErrorAction SilentlyContinue)) { break }
    }
    Get-Process -Name $steamProcs -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1
}

# Restore index.html cleanly if patched
$idxPath = Join-Path $SteamDir "steamui\index.html"
if (Test-Path $idxPath) {
    $html = [System.IO.File]::ReadAllText($idxPath)
    if ($html -match "STEAM-MH-STATIC") {
        $html = $html -replace '<script src="/steam_mh_static/bootstrap\.js"></script><!-- STEAM-MH-STATIC -->', ''
        [System.IO.File]::WriteAllText($idxPath, $html)
        Write-Host "Restored clean steamui\index.html" -ForegroundColor Green
    }
}

$desktopLnk = Join-Path ([Environment]::GetFolderPath("DesktopDirectory")) "Steam (美化版).lnk"
foreach ($p in @(
    (Join-Path $SteamDir "version.dll"),
    (Join-Path $SteamDir ".cef-enable-remote-debugging"),
    (Join-Path $SteamDir "steam_mh"),
    (Join-Path $SteamDir "steamui\steam_mh_bg"),
    (Join-Path $SteamDir "steamui\steam_mh_static"),
    (Join-Path $SteamDir "steamui\index.html.steam_mh.bak"),
    $desktopLnk
)) {
    if (Test-Path $p) {
        Remove-Item -Path $p -Recurse -Force
        Write-Host "Removed: $p" -ForegroundColor Green
    }
}

Write-Host "SteamBackdrop completely removed. Steam is restored to 100% vanilla state." -ForegroundColor Green
