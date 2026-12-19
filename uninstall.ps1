param([string]$SteamDir = "")

$ErrorActionPreference = "Stop"

# Use the same scoped confirmation and backups as the editor. This opens a dialog
# only. It never quits Steam or removes a DLL, old projects, or debugging settings.
$editor = Join-Path $PSScriptRoot "dist\SteamBackdrop.exe"
if (-not (Test-Path -LiteralPath $editor -PathType Leaf)) {
    & (Join-Path $PSScriptRoot "build.ps1")
}
if ([string]::IsNullOrWhiteSpace($SteamDir)) {
    & $editor --uninstall
} else {
    $target = (Resolve-Path -LiteralPath $SteamDir).Path
    & $editor --uninstall $target
}
