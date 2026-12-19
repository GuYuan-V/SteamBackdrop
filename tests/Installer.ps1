# Use a clean Windows test account. Never reuse or remove an existing installation.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'ConfigToolWpf\ConfigToolWpf.csproj'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
$setup = Join-Path $root "dist\release\SteamBackdrop-$version-Setup-x64.exe"
$source = Join-Path $root "build\installer\$version\ConfigTool.exe"
$checksum = (Get-FileHash -LiteralPath $source).Hash
$arp = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\SteamBackdrop'
$desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'SteamBackdrop.lnk'
$start = Join-Path ([Environment]::GetFolderPath('Programs')) 'SteamBackdrop.lnk'
$shell = New-Object -ComObject WScript.Shell
if (!(Get-Content -LiteralPath "$setup.sha256" -Raw).StartsWith((Get-FileHash -LiteralPath $setup).Hash.ToLowerInvariant())) {
    throw 'Installer checksum mismatch.'
}
foreach ($createDesktop in @($false, $true)) {
    foreach ($path in @($arp, $desktop, $start)) {
        if (Test-Path -LiteralPath $path) { throw "Existing installation or shortcut. Test stopped before installing." }
    }
    $folder = Join-Path $root ('build\setup-tests\' + [guid]::NewGuid().ToString('N') + '\安装测试 SteamBackdrop')
    $app = Join-Path $folder 'SteamBackdrop.exe'
    $uninstaller = Join-Path $folder 'Uninstall-SteamBackdrop.exe'
    $sentinel = Join-Path $folder 'preserve.txt'
    $option = if ($createDesktop) { '' } else { '/NODESKTOP' }
    # NSIS requires the unquoted /D argument at the end, including when it contains spaces.
    $process = Start-Process -FilePath $setup -ArgumentList "/S $option /D=$folder" -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Setup failed: $($process.ExitCode)" }
    $record = Get-ItemProperty -LiteralPath $arp
    if ($record.InstallLocation -ne $folder -or $record.UninstallString -ne ('"' + $uninstaller + '"')) {
        throw 'Unexpected installation path. Refusing to run uninstaller.'
    }
    try {
        if ($record.DisplayVersion -ne $version -or (Get-FileHash -LiteralPath $app).Hash -ne $checksum) {
            throw 'Unexpected version or editor hash.'
        }
        $files = @(Get-ChildItem -LiteralPath $folder -Force)
        if ($files.Count -ne 2 -or !(Test-Path -LiteralPath $uninstaller)) { throw 'Unexpected installed file list.' }
        if ((Test-Path -LiteralPath $desktop) -ne $createDesktop) { throw 'Desktop option ignored.' }
        if ($shell.CreateShortcut($start).TargetPath -ne $app) { throw 'Incorrect Start menu shortcut.' }
        if ($createDesktop -and $shell.CreateShortcut($desktop).TargetPath -ne $app) { throw 'Incorrect desktop shortcut.' }
        Set-Content -LiteralPath $sentinel -Value 'keep'
    }
    finally {
        $un = Start-Process -FilePath $uninstaller -ArgumentList '/S' -WindowStyle Hidden -Wait -PassThru
        if ($un.ExitCode -ne 0) { throw "Uninstall failed: $($un.ExitCode)" }
    }
    foreach ($path in @($app, $uninstaller, $desktop, $start, $arp)) {
        if (Test-Path -LiteralPath $path) { throw "Uninstall left an item: $path" }
    }
    if ((Get-Content -LiteralPath $sentinel) -ne 'keep') { throw 'Uninstaller removed unrelated data.' }
    Write-Host "PASS $version custom path, desktop=$createDesktop, Start menu, editor hash, uninstall and unrelated file preservation"
}
