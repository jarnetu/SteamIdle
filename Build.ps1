[CmdletBinding()]
param(
    [string] $OutputPath = (Join-Path $PSScriptRoot 'SteamIdle.exe')
)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sourceNames = 'Program.cs', 'MainWindow.cs', 'IdleVisuals.cs', 'SteamClient.cs', 'SteamAchievements.cs', 'SteamSchema.cs'
$sources = $sourceNames | ForEach-Object { Join-Path $PSScriptRoot $_ }
$icon = Join-Path $PSScriptRoot 'SteamIdle.ico'
$manifest = Join-Path $PSScriptRoot 'SteamIdle.manifest'

& $compiler /nologo /utf8output /codepage:65001 /platform:x64 /optimize+ /warnaserror+ /target:winexe `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/win32icon:$icon" "/win32manifest:$manifest" `
    "/resource:$icon,SteamIdle.Brand.ico" "/out:$OutputPath" $sources
if ($LASTEXITCODE -ne 0) { throw "Ошибка компиляции ($LASTEXITCODE)." }
