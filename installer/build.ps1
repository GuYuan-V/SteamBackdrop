param([string]$MakeNsis)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'ConfigToolWpf\ConfigToolWpf.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid project version.' }
if (!$MakeNsis) {
    $cmd = Get-Command makensis.exe -ErrorAction SilentlyContinue
    $MakeNsis = if ($cmd) { $cmd.Source } else { Join-Path ${env:ProgramFiles(x86)} 'NSIS\makensis.exe' }
}
$MakeNsis = (Resolve-Path -LiteralPath $MakeNsis).Path
$stage = Join-Path $root "build\installer\$version"
$dist = Join-Path $root 'dist\release'
New-Item -ItemType Directory -Force -Path $stage, $dist | Out-Null
$exe = Join-Path $stage 'ConfigTool.exe'
$file = "SteamBackdrop-$version-Setup-x64.exe"
$output = Join-Path $dist $file

# The installer contains one self-contained editor, never the contents of dist/.
& dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $stage --nologo
if ($LASTEXITCODE -ne 0) { throw 'Self-contained publish failed.' }
$info = (Get-Item -LiteralPath $exe).VersionInfo
if ($info.ProductVersion -ne $version -or $info.ProductName -ne 'SteamBackdrop') {
    throw 'Unexpected editor product metadata.'
}
& $MakeNsis /V2 /WX /INPUTCHARSET UTF8 "/DVERSION=$version" "/DPAYLOAD=$exe" "/DOUTPUT=$output" (Join-Path $PSScriptRoot 'SteamBackdrop.nsi')
if ($LASTEXITCODE -ne 0) { throw 'NSIS compilation failed.' }
if ((Get-Item -LiteralPath $output).VersionInfo.ProductVersion -ne $version) { throw 'Incorrect installer version.' }
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $output).Hash.ToLowerInvariant()
Set-Content -LiteralPath "$output.sha256" -Encoding ASCII -Value "$hash  $file"
Write-Host "Installer: $output"
Write-Host "SHA256: $hash"
