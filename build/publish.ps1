[CmdletBinding()]
param([string]$InnoCompiler, [switch]$PortableOnly)
. "$PSScriptRoot\environment.ps1"
Push-Location $QingheRoot
try {
    $dist = Join-Path $QingheRoot 'dist'
    $portable = Join-Path $dist 'portable'
    $stage = Join-Path $QingheRoot 'artifacts\publish'
    New-Item -ItemType Directory -Force -Path $portable,$stage | Out-Null
    $options = @('-c','Release','-r','win-x64','--self-contained','true',
        '-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true','-p:PublishTrimmed=false',
        '-p:NuGetLockFilePath=packages.publish.lock.json','-p:RestoreLockedMode=true','-o',$stage)
    Invoke-QingheDotNet publish 'src\Qinghe.Desktop\Qinghe.Desktop.csproj' @options @FeedOptions
    $app = Join-Path $portable '青禾记账电脑版.exe'
    Copy-Item -LiteralPath "$stage\Qinghe.Desktop.exe" -Destination $app -Force
    $textEncoding = New-Object System.Text.UTF8Encoding($true)
    $guide = Join-Path $portable '手机连接指南.txt'
    $notice = Join-Path $portable '第三方许可.txt'
    [IO.File]::WriteAllText($guide,([IO.File]::ReadAllText("$QingheRoot\docs\手机连接指南.txt") -replace "`r?`n","`r`n"),$textEncoding)
    $pkg = if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{Join-Path $env:USERPROFILE '.nuget\packages'}
    $runtimeVersion = (Get-Item "$stage\Qinghe.Desktop.exe").VersionInfo.FileVersion
    $runtime = (Get-Content "$QingheRoot\src\Qinghe.Desktop\obj\project.assets.json" -Raw -Encoding UTF8 | ConvertFrom-Json).project.frameworks.'net10.0-windows7.0'.downloadDependencies |
        Where-Object name -eq Microsoft.NETCore.App.Runtime.win-x64 | Select-Object -First 1
    if($runtime -and $runtime.version -match '\d+\.\d+\.\d+') { $runtimeRelease=$Matches[0] }
    else { $runtimeRelease='10.0.16' }
    $notices = @(
        "青禾记账电脑版 $runtimeVersion · 第三方软件许可",
        'QRCoder 1.10.0',
        [IO.File]::ReadAllText("$pkg\qrcoder\1.10.0\LICENSE.txt"),
        'Microsoft.Data.Sqlite 10.0.16 · Copyright (c) Microsoft Corporation. All rights reserved.',
        ".NET Runtime / ASP.NET Core / Windows Desktop Runtime $runtimeRelease",
        [IO.File]::ReadAllText("$pkg\microsoft.netcore.app.runtime.win-x64\$runtimeRelease\LICENSE.TXT"),
        [IO.File]::ReadAllText("$pkg\microsoft.windowsdesktop.app.runtime.win-x64\$runtimeRelease\LICENSE"),
        [IO.File]::ReadAllText("$pkg\microsoft.aspnetcore.app.runtime.win-x64\$runtimeRelease\LICENSE.txt"),
        'SQLite · Public domain',
        'SQLitePCLRaw 2.1.14 · Copyright 2014-2024 SourceGear, LLC',
        [IO.File]::ReadAllText("$PSScriptRoot\vendor\Apache-2.0.txt"),
        [IO.File]::ReadAllText("$pkg\microsoft.netcore.app.runtime.win-x64\$runtimeRelease\THIRD-PARTY-NOTICES.TXT"),
        [IO.File]::ReadAllText("$pkg\microsoft.aspnetcore.app.runtime.win-x64\$runtimeRelease\THIRD-PARTY-NOTICES.TXT")
    )
    [IO.File]::WriteAllText($notice,($notices -join "`r`n`r`n"),$textEncoding)
    $files = @($app,$guide,$notice)
    if (-not $PortableOnly) {
        if(-not $InnoCompiler) {
            $InnoCompiler=@($env:QINGHE_ISCC,"$BuildTools\inno\ISCC.exe",
                "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe","$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
                (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source) |
                Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
        }
        if(-not $InnoCompiler){throw '请安装 Inno Setup 6.7.4，或指定 -InnoCompiler，也可使用 -PortableOnly。'}
        & $InnoCompiler /Q "$PSScriptRoot\Qinghe.iss"
        if ($LASTEXITCODE -ne 0){throw '安装包编译失败。'}
        $files += "$dist\青禾记账电脑版-安装包-x64.exe"
    }
    $sums = foreach ($file in $files) {
        $checksum = Get-FileHash -LiteralPath $file -Algorithm SHA256
        $checksum.Hash.ToLowerInvariant() + '  ' + $file.Substring($dist.Length+1).Replace('\','/')
    }
    [IO.File]::WriteAllLines("$dist\SHA256SUMS.txt",[string[]]$sums,(New-Object System.Text.UTF8Encoding($false)))
    $sums
} finally {Pop-Location}
