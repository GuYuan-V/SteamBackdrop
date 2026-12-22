param([switch]$Legacy)
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root "src"
$pack = Join-Path $root "theme_pack"
$dist = Join-Path $root "dist"
$distTheme = Join-Path $dist "steam_mh"
$buildTmp = Join-Path $root "build"

New-Item -ItemType Directory -Force -Path $buildTmp, $dist, $distTheme | Out-Null

# Compile build\version.dll BEFORE dotnet publish so it is embedded inside ConfigTool.exe.
$clang = (Get-Command clang++ -ErrorAction SilentlyContinue).Source
if (-not $clang) {
    $clang = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages\MartinStorsjo.LLVM-MinGW*" -Recurse -Filter "clang++.exe" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
}
$builtDll = Join-Path $buildTmp "version.dll"
if ($clang -and ($Legacy -or -not (Test-Path -LiteralPath $builtDll))) {
    $dllProj = Join-Path $root "ConfigToolWpf\ConfigToolWpf.csproj"
    $dllVer = ([xml](Get-Content -LiteralPath $dllProj -Raw)).Project.PropertyGroup.Version
    $dllUtc = [DateTime]::UtcNow.ToString("yyyyMMddHHmmss")
    Write-Host "Compiling version.dll (v$dllVer, utc=$dllUtc)..." -ForegroundColor Cyan
    & $clang -std=c++20 -O2 -shared -static `
        -DUNICODE -D_UNICODE -DWIN32_LEAN_AND_MEAN `
        "-DSTEAMBACKDROP_DLL_VERSION=\`"$dllVer\`"" `
        "-DSTEAMBACKDROP_DLL_BUILD_UTC=\`"$dllUtc\`"" `
        (Join-Path $src "version_proxy.S") `
        (Join-Path $src "dllmain.cpp") `
        (Join-Path $src "iat_hook.cpp") `
        (Join-Path $src "cdp_client.cpp") `
        (Join-Path $src "theme_engine.cpp") `
        (Join-Path $src "version_proxy.def") `
        -lwinhttp -lws2_32 -lpsapi `
        -o $builtDll
    if ($LASTEXITCODE -ne 0) { throw "Failed to build version.dll" }
}

Write-Host "Publishing the standalone SteamBackdrop editor..." -ForegroundColor Cyan
$wpfProj = Join-Path $root "ConfigToolWpf\ConfigToolWpf.csproj"
$wpfOut  = Join-Path $buildTmp "wpf_pub"
& dotnet publish $wpfProj -c Release -o $wpfOut --nologo
if ($LASTEXITCODE -ne 0) { throw "Failed to build ConfigToolWpf" }
$editor = Join-Path $dist "SteamBackdrop.exe"
Copy-Item -LiteralPath (Join-Path $wpfOut "ConfigTool.exe") -Destination $editor -Force
Write-Host "Editor ready: $editor" -ForegroundColor Green
$compat = Join-Path $distTheme "ConfigTool.exe"
try {
    Copy-Item -LiteralPath $editor -Destination $compat -Force
} catch {
    if (-not (Get-Process -Name ConfigTool -ErrorAction SilentlyContinue | Where-Object Path -eq $compat)) { throw }
    Write-Warning "The compatibility copy is in use. Open $editor for the new version."
}
if (-not $Legacy) { return }
if (-not (Test-Path -LiteralPath $builtDll)) { throw "version.dll was not built (clang++ not found)." }
Copy-Item -LiteralPath $builtDll -Destination (Join-Path $dist "version.dll") -Force

Copy-Item -Path (Join-Path $pack "*") -Destination $distTheme -Recurse -Force
$loaderDir = Join-Path $distTheme "loader"
New-Item -ItemType Directory -Force -Path $loaderDir | Out-Null
Copy-Item -LiteralPath $builtDll -Destination (Join-Path $loaderDir "version.dll") -Force

Write-Host "`nBuild succeeded! Output ready in: $dist" -ForegroundColor Green
Get-ChildItem -Recurse $dist | Select-Object FullName, Length
