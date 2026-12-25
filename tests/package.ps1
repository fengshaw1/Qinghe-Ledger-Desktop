[CmdletBinding()]
param([switch]$StartApp)
# 本机回归仅安装到项目内的新建临时目录。首次启动会创建本应用的当前用户身份。
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root 'dist'
$register = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NoteMoney.Qinghe.Desktop_is1'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$product = '青禾记账电脑版.exe'
$setup = "$dist\青禾记账电脑版-安装包-x64.exe"
$portable = "$dist\portable\$product"
$ini = Join-Path $env:LOCALAPPDATA 'Qinghe\Desktop\preferences.json'
$w = Join-Path $root ('artifacts\install-' + [Guid]::NewGuid().ToString('N'))
$uninstall = Join-Path $w 'unins000.exe'
if (Test-Path -LiteralPath $register) {throw '检测到本项目正式安装记录，已跳过临时安装。请在干净的 Windows 用户下验证。'}
if (Test-Path -LiteralPath $w) {throw '临时路径已存在'}
if ($StartApp -and (Test-Path -LiteralPath $ini) -and (Get-Content $ini -Raw -Encoding UTF8 | ConvertFrom-Json).Resume) {
    throw '本机配置启用了自动监听。请在未配置自动监听的测试账号运行 -StartApp。'
}
$allowedFiles = @($product,'手机连接指南.txt','第三方许可.txt')
$contents = @(Get-ChildItem -LiteralPath "$dist\portable" -Force)
if($contents.Count -ne $allowedFiles.Count -or
    ($contents | Where-Object { $_.PSIsContainer -or $_.Name -notin $allowedFiles })) {
    throw '免安装目录有额外文件或缺少发布文件。请确认没有数据库、日志、凭据或测试样本。'
}
$mutex=$null
if ([Threading.Mutex]::TryOpenExisting('Local\Qinghe.NoteMoney.Desktop.v1',[ref]$mutex)) {
    $mutex.Dispose()
    throw '本项目正在运行，已取消验证。'
}
$manifest = [IO.File]::ReadAllLines("$dist\SHA256SUMS.txt")
$entries = @($allowedFiles | ForEach-Object {"portable/$_"}) + (Split-Path -Leaf $setup)
foreach ($line in $manifest) {
    $hash,$file = $line -split '  ',2
    if($file -notin $entries -or $hash -notmatch '^[0-9a-f]{64}$') { throw '清单包含无效或重复的文件' }
    $entries = @($entries | Where-Object {$_ -ne $file})
    if((Get-FileHash -LiteralPath (Join-Path $dist $file)).Hash -ne $hash) {throw "文件校验失败 $file"}
}
if($entries.Count){ throw '发布清单缺少文件' }
$before = (Get-ItemProperty -LiteralPath $run -ErrorAction SilentlyContinue).'Qinghe.Desktop'
$startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) '青禾记账电脑版'
$desktopIcon = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) '青禾记账电脑版.lnk'
if((Test-Path -LiteralPath $startMenu) -or (Test-Path -LiteralPath $desktopIcon)){throw '已有同名快捷方式，已取消验证。'}
function Invoke-QingheSetupProcess([string]$Exe,[string]$Parameters) {
    $p = Start-Process -FilePath $Exe -ArgumentList $Parameters -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit(90000)) {throw '安装程序超时。'}
    if ($p.ExitCode -ne 0) {throw "安装或卸载程序退出码 $($p.ExitCode)"}
}
function Test-QingheLaunch([string]$Exe) {
    $env:DOTNET_ROOT = Join-Path $w 'no-installed-net-runtime'
    $env:PATH = "$env:WINDIR\System32;$env:WINDIR"
    $p = Start-Process -FilePath $Exe -ArgumentList '--startup' -WindowStyle Hidden -PassThru
    try {
        for ($i=0;$i -lt 180;$i++) {
            Start-Sleep -Milliseconds 100
            $p.Refresh()
            if ($p.HasExited) {throw "启动程序已退出 $($p.ExitCode)"}
            if ($p.MainWindowTitle -eq '青禾记账电脑版' -and $p.Responding) {break}
        }
        if ($p.MainWindowTitle -ne '青禾记账电脑版') {throw "主窗口未出现 $($p.MainWindowTitle)"}
        $null=$p.WaitForInputIdle(5000)
        if (-not (Test-Path -LiteralPath "$env:LOCALAPPDATA\Qinghe\Desktop\devices.db")) {throw 'SQLite 数据库未加载'}
        if (Get-NetTCPConnection -State Listen -OwningProcess $p.Id -ErrorAction SilentlyContinue) {throw '未经用户操作出现监听'}
        if (-not ($p.Modules | Where-Object ModuleName -eq 'e_sqlite3.dll')){throw 'SQLite 引擎未加载'}
        $second = Start-Process -FilePath $Exe -ArgumentList '--startup' -WindowStyle Hidden -PassThru
        if (-not $second.WaitForExit(15000) -or $second.ExitCode -ne 0) {throw '单实例唤醒验证失败'}
        Write-Output 'PASS self-contained app / WPF startup / SQLite / no listening sockets / single instance'
    } finally {
        $env:DOTNET_ROOT = $savedRoot
        $env:PATH = $savedPath
        if(-not $p.HasExited) {
            $null=$p.CloseMainWindow()
            if(-not $p.WaitForExit(10000)) {throw '测试窗口没有正常退出。'}
            if($p.ExitCode -ne 0) {throw "退出码 $($p.ExitCode)"}
        }
    }
}
$savedPath = $env:PATH
$savedRoot = $env:DOTNET_ROOT
try {
    $silent = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
    Invoke-QingheSetupProcess $setup "$silent /DIR=`"$w`" /NOICONS /TASKS=`"`""
    if(-not (Test-Path -LiteralPath $uninstall)) {throw '未生成卸载程序'}
    if((Get-ItemPropertyValue -LiteralPath $register -Name 'InstallLocation').TrimEnd('\') -ne $w) {throw '安装路径异常'}
    foreach($file in $allowedFiles) {
        if((Get-FileHash -LiteralPath "$w\$file").Hash -ne (Get-FileHash -LiteralPath "$dist\portable\$file").Hash) {throw "安装包内容不符 $file"}
    }
    if($StartApp) {
        $oldConfig = if(Test-Path -LiteralPath $ini){ (Get-FileHash -LiteralPath $ini).Hash }
        Invoke-QingheSetupProcess "$w\$product" '--prepare-install'
        $newConfig = if(Test-Path -LiteralPath $ini){ (Get-FileHash -LiteralPath $ini).Hash }
        if($oldConfig -ne $newConfig) {throw '默认安装参数意外改变了偏好文件。'}
        Write-Output 'PASS default installer preferences / no changes to the existing preferences file'
    }
    if ((Get-ItemProperty -LiteralPath $run -ErrorAction SilentlyContinue).'Qinghe.Desktop' -ne $before -or
        (Test-Path -LiteralPath $desktopIcon)) {throw '意外改变了开机启动设置或桌面快捷方式。'}
    Write-Output 'PASS SHA256 / per-user install / installed executable and guides / autorun unchanged'
    if($StartApp) { Test-QingheLaunch "$w\$product" }
} finally {
    if (Test-Path -LiteralPath $uninstall) {
        Invoke-QingheSetupProcess $uninstall $silent
        for ($i=0;$i -lt 100 -and (Test-Path -LiteralPath $uninstall);$i++) {Start-Sleep -Milliseconds 100}
    }
}
if ((Test-Path -LiteralPath $register) -or (Test-Path -LiteralPath $w) -or (Test-Path -LiteralPath $startMenu)) {
    throw '临时安装未完全卸载。'
}
Write-Output 'PASS uninstall / no remaining app directory, uninstall registration or shortcuts'
