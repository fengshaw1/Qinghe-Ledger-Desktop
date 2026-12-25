[CmdletBinding()]
param([switch]$Link, [switch]$RequireQr, [switch]$Package, [switch]$NodePhone)
. "$PSScriptRoot\..\build\environment.ps1"
Push-Location $QingheRoot
try {
    Invoke-QingheDotNet restore Qinghe.slnx --locked-mode @FeedOptions
    Invoke-QingheDotNet build Qinghe.slnx -c Release --no-restore
    $phoneOptions=@()
    if($NodePhone) {
        $node=Get-Command node.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1
        $phoneOptions=@('--','--node-phone',$node.Source)
    }
    Invoke-QingheDotNet run --project tests\Qinghe.Tests -c Release --no-build @phoneOptions
    if($Link -or $RequireQr -or $Package) {
        # Windows 的应用执行别名可能排在真实解释器之前。
        $python = Get-Command python.exe,python3.exe -All -CommandType Application -ErrorAction SilentlyContinue |
            Where-Object { $_.Source -notlike '*\WindowsApps\*' } | Select-Object -First 1
        $oldModulePath = $env:PYTHONPATH
        try {
            if(Test-Path -LiteralPath "$BuildTools\py"){ $env:PYTHONPATH="$BuildTools\py;$oldModulePath" }
            $scanOptions=@()
            if($RequireQr) {
                if(-not $python){throw '未找到 Python 3，无法解码二维码。'}
                $scanOptions=@('--','artifacts','--scan',$python.Source,"$PSScriptRoot\check_qr.py")
            }
            Invoke-QingheDotNet run --project tests\Qinghe.VisualTests -c Release --no-build @scanOptions
            if($python){
                & $python.Source "$PSScriptRoot\check_qr.py"
                if($LASTEXITCODE -eq 77 -and -not $RequireQr){Write-Warning '未安装 Pillow 或 zxing-cpp，跳过独立扫码。'}
                elseif($LASTEXITCODE -ne 0){throw '二维码解码验证失败，请确认已安装 Python、Pillow 和 zxing-cpp。'}
            } else { Write-Warning '未找到 Python 3，跳过独立扫码。' }
        } finally { $env:PYTHONPATH=$oldModulePath }
    }
    if($Package){ & "$PSScriptRoot\package.ps1" -StartApp }
} finally { Pop-Location }
