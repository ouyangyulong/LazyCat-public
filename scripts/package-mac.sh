#!/bin/bash
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
project="$repo/src/LazyCat/LazyCat.csproj"
app_name='慵懒的猫'

case "${1:-$(uname -m)}" in
    arm64|osx-arm64) rid=osx-arm64 ;;
    x86_64|osx-x64) rid=osx-x64 ;;
    *) echo '用法：scripts/package-mac.sh [osx-arm64|osx-x64] [输出目录]' >&2; exit 2 ;;
esac

if command -v dotnet >/dev/null 2>&1; then
    dotnet_command="$(command -v dotnet)"
elif [ -x "$HOME/.dotnet/dotnet" ]; then
    dotnet_command="$HOME/.dotnet/dotnet"
else
    echo '打包需要 .NET 10 SDK。' >&2
    exit 1
fi

output_dir="${2:-$repo/outputs/macos-${rid#osx-}}"
mkdir -p "$output_dir"
output_dir="$(cd "$output_dir" && pwd)"
destination="$output_dir/$app_name.app"
if [ -e "$destination" ] || [ -L "$destination" ]; then
    printf '输出已存在，请指定另一个输出目录：%s\n' "$destination" >&2
    exit 1
fi

stage="$(mktemp -d "$output_dir/.lazycat-package.XXXXXX")"
trap 'rm -rf "$stage"' EXIT
bundle="$stage/$app_name.app"
contents="$bundle/Contents"
executables="$contents/MacOS"
resources="$contents/Resources"
iconset="$stage/LazyCat.iconset"
mkdir -p "$resources" "$iconset"

version="$("$dotnet_command" msbuild "$project" -nologo -getProperty:VersionPrefix)"
"$dotnet_command" publish "$project" -c Release -r "$rid" --self-contained true \
    -p:DebugType=None -warnaserror -o "$executables"
test -x "$executables/LazyCat"
rm -rf "$executables/runtimes/win-x64"
mv "$executables/ThirdParty" "$resources/ThirdParty"

# Keep managed DLLs and runtime metadata in Resources. Relative links retain
# the .NET apphost's published layout without treating the DLLs as Mach-O code.
mkdir -p "$resources/Managed"
for data in "$executables/"*.dll "$executables/"*.json "$executables/"*.txt; do
    [ -f "$data" ] || continue
    name="${data##*/}"
    mv "$data" "$resources/Managed/$name"
    ln -s "../Resources/Managed/$name" "$data"
done
# The apphost resolves LazyCat.dll to its Resources path before looking for
# hostfxr. Keep runtime and worker paths reachable from that directory too.
for native in "$executables/LazyCat" "$executables/"*.dylib "$executables/createdump" "$executables/runtimes"; do
    [ -e "$native" ] || continue
    name="${native##*/}"
    ln -s "../../MacOS/$name" "$resources/Managed/$name"
done

source_icon="$repo/src/LazyCat/Assets/LazyCatIcon.png"
system_icon="$stage/LazyCatSystemIcon.png"
/usr/bin/swift "$repo/scripts/render-mac-app-icon.swift" "$source_icon" "$system_icon"
for size in 16 32 128 256 512; do
    /usr/bin/sips -z "$size" "$size" "$system_icon" \
        --out "$iconset/icon_${size}x${size}.png" >/dev/null
    /usr/bin/sips -z "$((size * 2))" "$((size * 2))" "$system_icon" \
        --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
/usr/bin/iconutil -c icns "$iconset" -o "$resources/LazyCat.icns"

# Newer macOS uses this catalog to avoid adding highlights and shadows to the cat.
# The ICNS also supports packaging with Command Line Tools alone.
icon_name=''
icon_xcode="${DEVELOPER_DIR:-$(/usr/bin/xcode-select -p)}"
if [ ! -x "$icon_xcode/usr/bin/actool" ]; then
    icon_xcode=/Applications/Xcode.app/Contents/Developer
fi
if [ -x "$icon_xcode/usr/bin/actool" ]; then
    icon_document="$stage/LazyCat.icon"
    icon_output="$stage/icon-assets"
    mkdir -p "$icon_document/Assets" "$icon_output"
    cp "$repo/scripts/mac-app-icon.json" "$icon_document/icon.json"
    /usr/bin/sips -z 1024 1024 "$source_icon" --out "$icon_document/Assets/Cat.png" >/dev/null
    if DEVELOPER_DIR="$icon_xcode" "$icon_xcode/usr/bin/actool" "$icon_document" \
        --compile "$icon_output" --platform macosx --minimum-deployment-target 14.0 \
        --app-icon LazyCat --output-partial-info-plist "$icon_output/Info.plist" \
        >"$stage/actool.log" 2>&1 && [ -f "$icon_output/Assets.car" ]; then
        mv "$icon_output/Assets.car" "$resources/Assets.car"
        icon_name='<key>CFBundleIconName</key><string>LazyCat</string>'
    else
        cat "$stage/actool.log" >&2
        echo '图标目录编译失败，应用包将使用 ICNS 图标。' >&2
    fi
fi

cat > "$contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key><string>com.ouyangyulong.book</string>
  <key>CFBundleName</key><string>$app_name</string>
  <key>CFBundleDisplayName</key><string>$app_name</string>
  <key>CFBundleExecutable</key><string>LazyCat</string>
  <key>CFBundleIconFile</key><string>LazyCat.icns</string>
  $icon_name
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>CFBundleShortVersionString</key><string>$version</string>
  <key>CFBundleVersion</key><string>$version</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSAppleEventsUsageDescription</key>
  <string>用于通过访达复制和移动你在${app_name}中选择的文件。</string>
</dict>
</plist>
EOF
/usr/bin/plutil -lint "$contents/Info.plist" >/dev/null

# Sign native helpers and libraries first. The outer signature seals the
# apphost and the published files together.
find "$executables" -type f ! -path "$executables/LazyCat" -print0 |
    while IFS= read -r -d '' binary; do
        if /usr/bin/file -b "$binary" | grep -q 'Mach-O'; then
            /usr/bin/codesign --force --sign - "$binary"
            /usr/bin/codesign --verify --strict "$binary"
        fi
    done
/usr/bin/codesign --force --sign - "$bundle"
/usr/bin/codesign --verify --deep --strict "$bundle"

mv "$bundle" "$destination"
printf '%s\n' "$destination"
