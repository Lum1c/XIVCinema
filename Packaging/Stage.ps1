# Build a clean, version-checked deployment folder from an already compiled Release output.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Destination)
$ErrorActionPreference='Stop'
$base=[IO.Path]::GetDirectoryName($PSScriptRoot)
$release=Join-Path $base 'XIVCinema\bin\x64\Release'
$dest=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$payload=Join-Path $dest 'Payload'
if(Test-Path -LiteralPath $dest){throw 'Use a new staging folder.'}
[void][IO.Directory]::CreateDirectory($payload)
$hashes=@()
foreach($name in @('XIVCinema.dll','XIVCinema.json','Microsoft.Web.WebView2.Core.dll','WebView2Loader.dll')){
    $target=Join-Path $payload $name
    Copy-Item -LiteralPath (Join-Path $release $name) -Destination $target
    $hash=(Get-FileHash -Algorithm SHA256 -LiteralPath $target).Hash
    $hashes+="    '$name' = '$hash'"
    Write-Output "SHA256  $name  $hash"
}
$tool=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'XIVCinema.ps1'),[Text.Encoding]::UTF8)
if(!$tool.Contains('# PAYLOAD_HASHES')){throw 'Invalid packaging template'}
$tool=$tool.Replace('# PAYLOAD_HASHES',($hashes -join [Environment]::NewLine))
[IO.File]::WriteAllText((Join-Path $dest 'XIVCinema.ps1'),$tool,[Text.UTF8Encoding]::new($true))
Copy-Item -LiteralPath (Join-Path $base 'XIVCinema\LICENSE') -Destination (Join-Path $dest 'LICENSE-GPL-3.0.txt')
$nuget=Join-Path $env:USERPROFILE '.nuget\packages\microsoft.web.webview2\1.0.4314.35'
foreach($f in @('LICENSE.txt','NOTICE.txt')){
    Copy-Item -LiteralPath (Join-Path $nuget $f) -Destination (Join-Path $dest "WebView2-$f")
}
Write-Output "Staged $dest"
