#requires -Version 5.1
# XIVCinema CN – install and restore only this plugin. No game launch or profile database edits.
[CmdletBinding()]
param(
    [ValidateSet('Menu','Install','Restore','Status')][string]$Action = 'Menu',
    [string]$TestRoot = ''
)
Set-StrictMode -Version 2
$ErrorActionPreference = 'Stop'
$script:Version = '0.6.0.0'
$script:Expected = @{
# PAYLOAD_HASHES
}
$script:Utf8 = [System.Text.UTF8Encoding]::new($false)
$interactiveRun = ($Action -eq 'Menu')
function Assert-True([bool]$Value,[string]$Reason) { if(-not $Value) { throw $Reason } }
function Canonical([string]$Path) { return [IO.Path]::GetFullPath($Path).TrimEnd('\') }
function Ensure-Real([string]$Path) {
    $x=Get-Item -LiteralPath $Path -Force -ErrorAction Stop
    Assert-True (($x.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) "不处理链接或联接点：$Path"
    Assert-True ((Canonical $x.FullName) -eq (Canonical $Path)) "实际路径不符：$Path"
}
function Check-InRoot([string]$Path) {
    $p=Canonical $Path
    Assert-True ($p.StartsWith(($script:Root+'\'),[StringComparison]::OrdinalIgnoreCase)) "路径超出卫月根目录：$p"
    while($p -ne $script:Root) {
        if(Test-Path -LiteralPath $p) { Ensure-Real $p }
        $p=[IO.Path]::GetDirectoryName($p)
        Assert-True (-not [string]::IsNullOrEmpty($p)) '路径无法验证。'
    }
    Ensure-Real $script:Root
}
function Ensure-Dir([string]$Path) {
    Check-InRoot $Path
    [void][IO.Directory]::CreateDirectory($Path)
    Check-InRoot $Path
}
function Move-Safe([string]$From,[string]$To) {
    Check-InRoot $From; Check-InRoot $To
    Assert-True (-not (Test-Path -LiteralPath $To)) "目标已存在，禁止覆盖：$To"
    $s=Canonical (Resolve-Path -LiteralPath $From -ErrorAction Stop).ProviderPath
    $parentDir=[IO.Path]::GetDirectoryName($To)
    $d=Canonical (Resolve-Path -LiteralPath $parentDir -ErrorAction Stop).ProviderPath
    Assert-True ($s -eq (Canonical $From) -and $d -eq (Canonical $parentDir)) '拒绝移动：解析路径不一致。'
    Assert-True ($s -ne $script:Plugin -and $s -ne $script:Vault -and $s -ne $script:Configs) '拒绝移动根目录。'
    Move-Item -LiteralPath $s -Destination $To -ErrorAction Stop
}
function Read-Json([string]$Path) { return (ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($Path,[Text.Encoding]::UTF8))) }
function Write-Json([string]$Path,$Object) {
    Check-InRoot $Path
    [IO.File]::WriteAllText($Path,($Object|ConvertTo-Json -Depth 24),$script:Utf8)
}
function Hash([string]$Path) { Ensure-Real $Path; return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
function Copy-Checked([string]$From,[string]$To) {
    Ensure-Real $From; Check-InRoot $To
    Assert-True (-not (Test-Path -LiteralPath $To)) "文件已存在：$To"
    Copy-Item -LiteralPath $From -Destination $To -ErrorAction Stop
    Assert-True ((Hash $From) -eq (Hash $To)) "复制校验失败：$From"
}
function Files([string]$Dir) {
    Ensure-Real $Dir
    $files=@(Get-ChildItem -LiteralPath $Dir -Force | Sort-Object -Property Name)
    foreach($f in $files) {
        Ensure-Real $f.FullName
        Assert-True (-not $f.PSIsContainer) "版本目录含额外子目录，请先人工检查：$($f.Name)"
        [pscustomobject]@{Name=$f.Name; SHA256=(Hash $f.FullName)}
    }
}
function Verify-Tree([string]$Dir,$Inventory) {
    $actual=@(Files $Dir)
    Assert-True ($actual.Count -eq @($Inventory).Count) '版本文件数与备份清单不符。'
    foreach($f in $actual) {
        $e=@($Inventory | Where-Object {$_.Name -ceq $f.Name})
        Assert-True ($e.Count -eq 1 -and $e[0].SHA256 -eq $f.SHA256) "版本文件校验失败：$($f.Name)"
    }
}
function Copy-Tree([string]$Source,[string]$To) {
    $list=@(Files $Source)
    Ensure-Dir $To
    foreach($f in $list){ Copy-Checked (Join-Path $Source $f.Name) (Join-Path $To $f.Name) }
    Verify-Tree $To $list
}
function No-Game {
    $running=@(Get-Process -Name 'ffxiv','ffxiv_dx11' -ErrorAction SilentlyContinue)
    Assert-True ($running.Count -eq 0) '请先完全退出 FF14，再进行安装或还原。不会自动关闭游戏。'
}
function Current {
    if(-not (Test-Path -LiteralPath $script:Plugin)) { return $null }
    Check-InRoot $script:Plugin
    $versions=@(Get-ChildItem -LiteralPath $script:Plugin -Force)
    if($versions.Count -eq 0) {return $null}
    Assert-True ($versions.Count -eq 1 -and $versions[0].PSIsContainer -and $versions[0].Name -in @('0.1.0.0','0.2.0.0','0.3.0.0','0.4.0.0','0.5.0.0',$script:Version)) '安装目录不是单个受支持版本，已停止，未覆盖任何版本。'
    $v=$versions[0]
    Check-InRoot $v.FullName
    $json=Join-Path $v.FullName 'XIVCinema.json'
    $dll=Join-Path $v.FullName 'XIVCinema.dll'
    Check-InRoot $json;Check-InRoot $dll
    $m=Read-Json $json
    Assert-True ($m.InternalName -ceq 'XIVCinema' -and $m.AssemblyVersion -eq $v.Name) '目录/清单版本不一致。'
    $fv=[Diagnostics.FileVersionInfo]::GetVersionInfo($dll)
    Assert-True ($fv.FileVersion -eq $v.Name) 'DLL 版本与清单不一致。'
    return [pscustomobject]@{Folder=$v.FullName;Version=$v.Name;Manifest=$m;Digest=(Hash $dll)}
}
function Check-Payload {
    Assert-True ($script:Expected.Count -ge 4) '分发清单不完整。'
    Ensure-Real $script:Payload
    foreach($name in $script:Expected.Keys) {
        Assert-True ((Hash (Join-Path $script:Payload $name)) -eq $script:Expected[$name]) "安装文件校验失败：$name"
    }
    $m=Read-Json (Join-Path $script:Payload 'XIVCinema.json')
    Assert-True ($m.InternalName -ceq 'XIVCinema' -and $m.AssemblyVersion -eq $script:Version -and $m.DalamudApiLevel -eq 15) '安装文件版本与工具不符。'
}
function Snapshot([string]$Operation,$Old) {
    $id=([DateTime]::UtcNow.ToString("yyyyMMdd-HHmmss-fff")+'-'+[guid]::NewGuid().ToString('N').Substring(0,6)+'-'+$Operation)
    $dir=Join-Path $script:Vault $id
    Ensure-Dir $dir
    $oldVersion=''; $oldFiles=@(); $configHash=''
    if($null -ne $Old) {
        $oldVersion=$Old.Version
        $oldFiles=@(Files $Old.Folder)
        Copy-Tree $Old.Folder (Join-Path $dir 'Before')
        Verify-Tree (Join-Path $dir 'Before') $oldFiles
    }
    if(Test-Path -LiteralPath $script:Config) {
        Check-InRoot $script:Config
        $configHash=Hash $script:Config
        Copy-Checked $script:Config (Join-Path $dir 'BeforeConfig.json')
    }
    $meta=[ordered]@{Operation=$Operation;Plugin='XIVCinema';From=$oldVersion;Files=$oldFiles;ConfigHash=$configHash;CreatedUtc=[DateTime]::UtcNow.ToString('o')}
    Write-Json (Join-Path $dir 'Snapshot.json') $meta
    Write-Host "备份已核对：$dir （$($oldFiles.Count) 个插件文件，配置独立保存）"
    return $dir
}
function Get-RestoreSource($Old) {
    Assert-True ($null -ne $Old -and $Old.Version -eq $script:Version) '未安装此工具对应的 0.6.0.0，无须还原。'
    Assert-True ($Old.Digest -eq $script:Expected['XIVCinema.dll']) '当前 DLL 不是这份安装包的构建，禁止还原覆盖。'
    Check-InRoot $script:Vault
    $dirs=@(Get-ChildItem -LiteralPath $script:Vault -Directory -Filter '*-Install'|Sort-Object -Property Name -Descending)
    foreach($d in $dirs){
        Check-InRoot $d.FullName
        $marker=Join-Path $d.FullName 'Complete.json'; Check-InRoot $marker
        if(-not (Test-Path -LiteralPath $marker)){continue}
        $done=Read-Json $marker
        if($done.Version -ne $script:Version -or $done.Digest -ne $Old.Digest -or $done.Id -ne $Old.Manifest.WorkingPluginId){continue}
        $snap=Join-Path $d.FullName 'Snapshot.json';Check-InRoot $snap
        Assert-True ((Hash $snap) -eq $done.SnapshotHash) '备份索引已变化，停止还原。'
        $m=Read-Json $snap
        Assert-True ($m.Plugin -ceq 'XIVCinema' -and $m.Operation -eq 'Install' -and $m.From -in @('','0.1.0.0','0.2.0.0','0.3.0.0','0.4.0.0','0.5.0.0')) '无法识别的旧版清单。'
        if($m.From) {
            $dir=Join-Path $d.FullName 'Before';Check-InRoot $dir
            Verify-Tree $dir $m.Files
        }
        if($m.ConfigHash) { Assert-True ((Hash (Join-Path $d.FullName 'BeforeConfig.json')) -eq $m.ConfigHash) '旧配置校验失败。' }
        return [pscustomobject]@{Folder=$d.FullName;Data=$m}
    }
    throw '未找到与这次安装相符的完整备份，请勿手动删除当前版本。'
}
function Execute-Change([string]$Operation) {
    No-Game
    $current=Current
    $new='';$source=$null
    if ($Operation -eq 'Install') {
        Check-Payload
        $api=Join-Path $script:Root 'addon\Hooks\dev\Dalamud.dll'
        Assert-True ((Test-Path -LiteralPath $api -PathType Leaf) -and [Diagnostics.FileVersionInfo]::GetVersionInfo($api).FileMajorPart -eq 15) '需先安装卫月国服 API 15。'
        $abi=Join-Path $script:Root 'addon\Hooks\dev\FFXIVClientStructs.dll'
        Assert-True (Test-Path -LiteralPath $abi -PathType Leaf) '卫月客户端结构缺失。'
        $abiVersion=[Reflection.AssemblyName]::GetAssemblyName($abi).Version
        Assert-True ($abiVersion.Major -eq 7 -and $abiVersion.Minor -eq 58) '仅支持已核对的国服 7.58 客户端结构，未覆盖旧版。'
        if($null -ne $current -and $current.Version -eq $script:Version) {
            foreach($f in $script:Expected.Keys) {
                if($f -ne 'XIVCinema.json') { Assert-True ((Hash (Join-Path $current.Folder $f)) -eq $script:Expected[$f]) "已有同版本但文件不同：$f。请先使用原安装工具还原。" }
            }
            Write-Host '已安装相同构建，无须再次覆盖。'
            return
        }
        $new=$script:Version
    } else {
        $source=Get-RestoreSource $current
        $new=$source.Data.From
        Write-Host "选中安装前快照：$($source.Folder)"
    }
    Ensure-Dir $script:Plugin
    Ensure-Dir $script:Configs
    Check-InRoot $script:Config
    $slot=Snapshot $Operation $current
    $staging=Join-Path $slot 'Staging'
    $park=Join-Path $slot 'Parked'
    $priorCfg=Join-Path $slot 'ParkedConfig.json'
    $changeCfg=$Operation -eq 'Restore'
    $nextCfg=Join-Path $slot 'ConfigNext.json'
    $target=''
    if($new) {
        $target=Join-Path $script:Plugin $new
        Check-InRoot $target
        Assert-True (-not (Test-Path -LiteralPath $target)) '目标版本已存在。'
        if($Operation -eq 'Install') {
            Ensure-Dir $staging
            foreach($name in $script:Expected.Keys) {
                Copy-Checked (Join-Path $script:Payload $name) (Join-Path $staging $name)
            }
            $candidate=Join-Path $staging 'XIVCinema.json'
            $meta=Read-Json $candidate
            $fields=[ordered]@{Disabled=$false;Testing=$false;ScheduledForDeletion=$false;InstalledFromUrl='';WorkingPluginId=[guid]::NewGuid().ToString();LoadPriority=0;_Dip17Channel='stable'}
            foreach($key in $fields.Keys) {
                $item=$fields[$key]
                if($null -ne $current -and $current.Manifest.PSObject.Properties[$key]) { $item=$current.Manifest.$key }
                $meta|Add-Member -NotePropertyName $key -NotePropertyValue $item -Force
            }
            Assert-True (-not $meta.ScheduledForDeletion) '旧版本正在等待删除，请先在卫月取消卸载。'
            Write-Json $candidate $meta
        } else {
            Copy-Tree (Join-Path $source.Folder 'Before') $staging
            Verify-Tree $staging $source.Data.Files
        }
        $ready=@(Files $staging)
    }
    if($changeCfg -and $source.Data.ConfigHash){ Copy-Checked (Join-Path $source.Folder 'BeforeConfig.json') $nextCfg }
    $saved=Read-Json (Join-Path $slot 'Snapshot.json')
    No-Game
    if($null -ne $current){Verify-Tree $current.Folder $saved.Files}
    if($saved.ConfigHash) {Assert-True ((Hash $script:Config) -eq $saved.ConfigHash) '配置在备份后变化，请重试。'}
    else {Assert-True (-not (Test-Path -LiteralPath $script:Config)) '备份后出现配置，请重试。'}
    $parked=$false; $placed=$false; $parkedCfg=$false; $placedCfg=$false
    try {
        if($null -ne $current){Move-Safe $current.Folder $park; $parked=$true}
        if($new){Move-Safe $staging $target; $placed=$true; Verify-Tree $target $ready}
        if($changeCfg) {
            if(Test-Path -LiteralPath $script:Config){Move-Safe $script:Config $priorCfg; $parkedCfg=$true}
            if(Test-Path -LiteralPath $nextCfg){Move-Safe $nextCfg $script:Config;$placedCfg=$true}
            if($source.Data.ConfigHash){Assert-True ((Hash $script:Config) -eq $source.Data.ConfigHash) '恢复后的配置校验失败。'}
            else {Assert-True (-not (Test-Path -LiteralPath $script:Config)) '原版无配置，还原失败。'}
        }
        $active=Current
        $done=[ordered]@{Version=$new; Digest=''; Id=''; SnapshotHash=(Hash (Join-Path $slot 'Snapshot.json'))}
        if($new){
            Assert-True ($null -ne $active -and $active.Version -eq $new) '活动版本校验失败。'
            $done.Digest=$active.Digest
            if($active.Manifest.PSObject.Properties['WorkingPluginId']){$done.Id=$active.Manifest.WorkingPluginId}
            if($changeCfg){Verify-Tree $active.Folder $source.Data.Files}
            else {Assert-True ($done.Digest -eq $script:Expected['XIVCinema.dll']) '安装 DLL 校验失败。'}
        } else {Assert-True ($null -eq $active) '还原初始空安装状态失败。'}
        Write-Json (Join-Path $slot 'Complete.json') $done
        Write-Host "完成：$Operation  版本：$new  SHA256：$($done.Digest)"
    } catch {
        $problem=$_
        Write-Warning "切换失败，正在撤销。保留备份于 $slot"
        if($placedCfg){Move-Safe $script:Config (Join-Path $slot 'FailedConfig.json')}
        if($parkedCfg){Move-Safe $priorCfg $script:Config}
        if($placed){Move-Safe $target (Join-Path $slot 'Failed')}
        if($parked){Move-Safe $park $current.Folder}
        throw $problem
    }
}
try {
    $actual=Canonical (Join-Path $env:APPDATA 'XIVLauncherCN')
    $script:Root=$actual
    if($TestRoot){
        $dir=Canonical $TestRoot
        Assert-True ($dir -ne $actual -and [IO.Path]::GetFileName($dir) -eq 'XIVLauncherCN' -and (Test-Path -LiteralPath (Join-Path $dir 'cinema-roundtrip.test') -PathType Leaf)) '测试目录必须为带有验证标记的独立副本。'
        $script:Root=$dir
    }
    Ensure-Real $script:Root
    $script:Plugin=Join-Path $script:Root 'installedPlugins\XIVCinema'
    $script:Vault=Join-Path $script:Root 'backups\XIVCinema'
    $script:Configs=Join-Path $script:Root 'pluginConfigs'
    $script:Config=Join-Path $script:Configs 'XIVCinema.json'
    $script:Payload=Join-Path $PSScriptRoot 'Payload'
    if($interactiveRun) {
        Write-Host 'XIVCinema 0.6.0  /  仅适用卫月国服 API 15'
        if(Test-Path -LiteralPath $script:Payload){Write-Host '1  备份后安装或更新'}
        Write-Host '2  恢复安装前的插件及配置（会先备份现状）'
        Write-Host '3  只检查当前版本'
        $choice=Read-Host '请输入数字，直接按回车取消'
        if($choice -eq '1' -and (Test-Path -LiteralPath $script:Payload)){$Action='Install'}
        elseif($choice -eq '2'){$Action='Restore'}
        elseif($choice -eq '3'){$Action='Status'}
        else{return}
    }
    if($Action -eq 'Status') {
        $c=Current
        if($null -eq $c) { Write-Host '未安装 XIVCinema。' }
        else {
            Write-Host "XIVCinema   $($c.Version)   SHA256 $($c.Digest)"
            if($c.Version -eq $script:Version) {
                foreach($name in $script:Expected.Keys){
                    if($name -ne 'XIVCinema.json'){Assert-True ((Hash (Join-Path $c.Folder $name)) -eq $script:Expected[$name]) "校验失败：$name"}
                }
                Write-Host '运行文件校验通过。'
            }
        }
        Write-Host "备份目录：$script:Vault"
    } else { Execute-Change $Action }
} catch {
    if($interactiveRun){Write-Warning $_.Exception.Message} else {throw}
} finally {
    if($interactiveRun) { [void](Read-Host '按回车关闭窗口') }
}
