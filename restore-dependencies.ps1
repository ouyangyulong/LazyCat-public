$ErrorActionPreference = 'Stop'

if ($env:CODEX_SANDBOX_NETWORK_DISABLED -eq '1') {
    Write-Host '当前执行环境禁止联网。请在 Windows 开始菜单打开 PowerShell 后运行此脚本。'
    exit 1
}

$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot 'work/dotnet'
$env:NUGET_PACKAGES = Join-Path $PSScriptRoot 'work/packages'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

$dotnet = Join-Path $PSScriptRoot 'work/dotnet-10/dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) { $dotnet = 'dotnet' }
& $dotnet restore (Join-Path $PSScriptRoot 'src/LazyCat/LazyCat.csproj') --configfile (Join-Path $PSScriptRoot 'NuGet.Config')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host '依赖已下载完成。'
