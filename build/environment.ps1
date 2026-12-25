$ErrorActionPreference = 'Stop'
$QingheRoot = Split-Path -Parent $PSScriptRoot
$BuildTools = Join-Path $env:LOCALAPPDATA 'QingheBuild'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = 'true'
$env:DOTNET_NOLOGO = '1'
if (Test-Path -LiteralPath "$BuildTools\sdk\dotnet.exe") {
    $env:DOTNET_ROOT = "$BuildTools\sdk"
    $env:Path = "$env:DOTNET_ROOT;$env:Path"
}
if (-not (Get-Command dotnet.exe -ErrorAction SilentlyContinue)) {
    throw '请先安装 .NET 10 SDK。'
}
$FeedOptions = @()
if ($env:QINGHE_FEED) { $FeedOptions = @('--source',$env:QINGHE_FEED) }
elseif (Test-Path -LiteralPath "$BuildTools\packages\microsoft.data.sqlite.10.0.16.nupkg") {
    $FeedOptions = @('--source',"$BuildTools\packages")
}
function Invoke-QingheDotNet {
    & dotnet.exe @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) 失败，退出码 $LASTEXITCODE" }
}
