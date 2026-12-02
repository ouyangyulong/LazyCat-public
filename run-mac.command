#!/bin/sh
set -eu

project_root=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
if command -v dotnet >/dev/null 2>&1; then
    dotnet_command=$(command -v dotnet)
elif [ -x "$HOME/.dotnet/dotnet" ]; then
    dotnet_command="$HOME/.dotnet/dotnet"
else
    printf '%s\n' '未找到 .NET SDK，请先安装兼容 .NET 10 的 SDK。' >&2
    exit 1
fi

application="$project_root/src/LazyCat/bin/Release/net10.0/LazyCat.dll"
# Let MSBuild track source, resources, project references and deleted inputs.
# A failed build must stop here instead of silently opening an older DLL.
"$dotnet_command" build "$project_root/src/LazyCat/LazyCat.csproj" -c Release --nologo -v quiet
exec "$dotnet_command" "$application" "$@"
