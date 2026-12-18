$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root "src"
$pack = Join-Path $root "theme_pack"
$dist = Join-Path $root "dist"
$distTheme = Join-Path $dist "steam_mh"
$buildTmp = Join-Path $root "build"

New-Item -ItemType Directory -Force -Path $buildTmp, $dist, $distTheme | Out-Null

Write-Host "[1/3] Compiling version.dll (x64 proxy + CDP theme loader)..." -ForegroundColor Cyan
& clang++ -std=c++20 -O2 -shared -static `
    -DUNICODE -D_UNICODE -DWIN32_LEAN_AND_MEAN `
    (Join-Path $src "version_proxy.S") `
    (Join-Path $src "dllmain.cpp") `
    (Join-Path $src "iat_hook.cpp") `
    (Join-Path $src "cdp_client.cpp") `
    (Join-Path $src "theme_engine.cpp") `
    (Join-Path $src "version_proxy.def") `
    -lwinhttp -lws2_32 -lpsapi `
    -o (Join-Path $dist "version.dll")

if ($LASTEXITCODE -ne 0) { throw "Failed to build version.dll" }

Write-Host "[2/3] Publishing ConfigTool.exe (modern WPF GUI with live Steam preview)..." -ForegroundColor Cyan
$wpfProj = Join-Path $root "ConfigToolWpf\ConfigToolWpf.csproj"
$wpfOut  = Join-Path $buildTmp "wpf_pub"
& dotnet publish $wpfProj -c Release -o $wpfOut --nologo
if ($LASTEXITCODE -ne 0) { throw "Failed to build ConfigToolWpf" }
Copy-Item -Path (Join-Path $wpfOut "ConfigTool.exe") -Destination (Join-Path $distTheme "ConfigTool.exe") -Force

Write-Host "[3/3] Packaging theme_pack into dist\steam_mh..." -ForegroundColor Cyan
Copy-Item -Path (Join-Path $pack "*") -Destination $distTheme -Recurse -Force
$loaderDir = Join-Path $distTheme "loader"
New-Item -ItemType Directory -Force -Path $loaderDir | Out-Null
Copy-Item -Path (Join-Path $dist "version.dll") -Destination (Join-Path $loaderDir "version.dll") -Force

Write-Host "`nBuild succeeded! Output ready in: $dist" -ForegroundColor Green
Get-ChildItem -Recurse $dist | Select-Object FullName, Length
