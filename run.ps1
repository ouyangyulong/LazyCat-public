$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot 'work/dotnet'
$env:NUGET_PACKAGES = Join-Path $PSScriptRoot 'work/packages'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$dotnet = Join-Path $PSScriptRoot 'work/dotnet-10/dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) { $dotnet = 'dotnet' }
& $dotnet run --project (Join-Path $PSScriptRoot 'src/LazyCat/LazyCat.csproj')
exit $LASTEXITCODE
