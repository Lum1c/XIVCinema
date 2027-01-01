# Exercise the exact release installer on a disposable independent copy of the old installation.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Package,[switch]$Fresh,[string]$Original='',[string]$Recovery='')
$ErrorActionPreference='Stop'
Set-StrictMode -Version 2
function Check([bool]$ok,[string]$name) { if(!$ok){throw $name};Write-Output "OK: $name" }
$base=[IO.Path]::GetDirectoryName($PSScriptRoot)
$real=Join-Path $env:APPDATA 'XIVLauncherCN'
$parent=Join-Path $base ('check-'+[guid]::NewGuid().ToString('N').Substring(0,7))
$root=Join-Path $parent 'XIVLauncherCN'
$testTool=Join-Path ((Resolve-Path -LiteralPath $Package).ProviderPath) 'XIVCinema.ps1'
$hooks=Join-Path $root 'addon\Hooks\dev'
$dest=Join-Path $root 'installedPlugins\XIVCinema'
$version='0.5.0.0'
if(!$Fresh){
    if(!$Original){$Original=Join-Path $real 'installedPlugins\XIVCinema\0.5.0.0'}
    $src=(Resolve-Path -LiteralPath $Original).ProviderPath
    $version=(Get-Content -LiteralPath (Join-Path $src 'XIVCinema.json') -Raw -Encoding utf8|ConvertFrom-Json).AssemblyVersion
    if($version -notin @('0.1.0.0','0.2.0.0','0.3.0.0','0.4.0.0','0.5.0.0')){throw 'Use a local 0.1, 0.2, 0.3, 0.4.0 or 0.5.0 installation folder'}
}
if(!$Recovery){$Recovery=$testTool}
$old=Join-Path $dest $version
$next=Join-Path $dest '0.6.0.0'
$cfg=Join-Path $root 'pluginConfigs\XIVCinema.json'
foreach($dir in $hooks,$dest,[IO.Path]::GetDirectoryName($cfg)) { [void][IO.Directory]::CreateDirectory($dir) }
[IO.File]::WriteAllText((Join-Path $root 'cinema-roundtrip.test'),'test')
Copy-Item -LiteralPath (Join-Path $real 'addon\Hooks\dev\Dalamud.dll') -Destination $hooks
Copy-Item -LiteralPath (Join-Path $real 'addon\Hooks\dev\FFXIVClientStructs.dll') -Destination $hooks
$sentinel=Join-Path $root 'pluginConfigs\XIVCinema\player-v2\do-not-touch.txt'
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($sentinel))
[IO.File]::WriteAllText($sentinel,'preserve')
if(!$Fresh){
    [void][IO.Directory]::CreateDirectory($old)
    foreach($f in (Get-ChildItem -LiteralPath $src -File -Force)){Copy-Item -LiteralPath $f.FullName -Destination $old}
    [IO.File]::WriteAllText($cfg,'{"Version":3,"ScreenWorldWidth":9.5,"Volume":0.65,"FullHD":true,"UseWebPlayer":true,"TargetFps":30}')
    $cfgHash=(Get-FileHash -LiteralPath $cfg).Hash
}
Write-Output "PowerShell $($PSVersionTable.PSVersion). Isolated test: $root"
try {
    & $testTool -Action Status -TestRoot $root
    & $testTool -Action Install -TestRoot $root
    Check ((Test-Path -LiteralPath $next) -and !(Test-Path -LiteralPath $old)) 'new version only'
    & $testTool -Action Status -TestRoot $root
    $manifest=Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $next 'XIVCinema.json')|ConvertFrom-Json
    if(!$Fresh){
        $orig=Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $src 'XIVCinema.json')|ConvertFrom-Json
        Check ($manifest.WorkingPluginId -eq $orig.WorkingPluginId -and $manifest.Disabled -eq $orig.Disabled) 'identity and enabled status preserved'
        Check ($cfgHash -eq (Get-FileHash -LiteralPath $cfg).Hash) 'config unmodified by install'
    } else {Check (-not [string]::IsNullOrEmpty($manifest.WorkingPluginId)) 'new identity created'}
    & $testTool -Action Install -TestRoot $root
    Check (@(Get-ChildItem -Directory -LiteralPath (Join-Path $root 'backups\XIVCinema') -Filter '*-Install').Count -eq 1) 'idempotent install'
    [IO.File]::WriteAllText($cfg,'{"Version":4,"Muted":true,"FastFrames":true,"Danmaku":true}')
    & $Recovery -Action Restore -TestRoot $root
    Check (!(Test-Path -LiteralPath $next)) 'released version safely parked'
    if(!$Fresh){
        $beforeFiles=@(Get-ChildItem -File -Force -LiteralPath $src)
        Check ($beforeFiles.Count -eq @(Get-ChildItem -File -Force -LiteralPath $old).Count) 'restored file count'
        foreach($f in $beforeFiles){
            Check ((Get-FileHash -LiteralPath $f.FullName).Hash -eq (Get-FileHash -LiteralPath (Join-Path $old $f.Name)).Hash) ("SHA256: "+$f.Name)
        }
        Check ($cfgHash -eq (Get-FileHash -LiteralPath $cfg).Hash) 'byte-identical original config'
    } else {
        Check (!(Test-Path -LiteralPath $cfg) -and @(Get-ChildItem -Force -LiteralPath $dest).Count -eq 0) 'no plugin and no config after first-install restore'
    }
    Check ([IO.File]::ReadAllText($sentinel) -eq 'preserve') 'private browser data untouched'
    & $testTool -Action Status -TestRoot $root
    Write-Output 'PASS restore roundtrip'
} catch { Write-Output $_.ScriptStackTrace; throw }
