#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$DalamudHooks=(Join-Path $env:APPDATA 'XIVLauncherCN\addon\Hooks\dev'),
    [switch]$CheckBili,
    [switch]$Bench,
    [string]$Stage=''
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version 2
function Run([string[]]$Command) {
    Write-Output ("[command] dotnet " + ($Command -join ' '))
    & dotnet @Command
    $code=$LASTEXITCODE
    Write-Output "[exit] $code"
    if($code -ne 0){throw "dotnet exited with code $code"}
}
Push-Location -LiteralPath $PSScriptRoot
try {
    $hooks=(Resolve-Path -LiteralPath $DalamudHooks).ProviderPath
    if(!(Test-Path -LiteralPath (Join-Path $hooks 'Dalamud.dll'))){throw 'Missing Dalamud.dll'}
    Run @('--version')
    Run @('build','XIVCinema','-c','Release','-p:Platform=x64',"-p:DalamudHooks=$hooks")
    foreach($p in 'Tests','LoadCheck','ChatProbe'){Run @('build',$p,'-c','Release',"-p:DalamudHooks=$hooks")}
    $release=Join-Path $PSScriptRoot 'XIVCinema\bin\x64\Release'
    $load='LoadCheck\bin\Release\net10.0-windows\LoadCheck.dll'
    Run @($load,$release,$hooks)
    Run @('ChatProbe\bin\Release\net10.0-windows\ChatProbe.dll')
    $test='Tests\bin\Release\net10.0-windows\Cinema.Tests.dll'
    Run @($test,'all','probe')
    if ($Bench){
        Run @($test,'fit','probe')
        Run @($test,'bench','probe','60')
        Run @($test,'bench720','probe','60')
    }
    if ($CheckBili){
        Run @($test,'metadata','probe')
        Run @($test,'shell','probe')
        Run @($test,'site','probe')
    }
    if($Stage) {
        $target=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Stage)
        & (Join-Path $PSScriptRoot 'Packaging\Stage.ps1') -Destination $target
        foreach($doc in 'README.zh-CN.md','THIRD_PARTY_NOTICES.md'){
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot "Packaging\$doc") -Destination $target
        }
        Run @($load,(Join-Path $target 'Payload'),$hooks)
    }
    Write-Output 'PASS build and requested checks. No game launch or installation.'
} finally { Pop-Location }
