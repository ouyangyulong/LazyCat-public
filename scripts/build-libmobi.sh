#!/bin/bash
set -euo pipefail

repo="$(cd "$(dirname "$0")/.." && pwd)"
archive="$repo/src/LazyCat/ThirdParty/LibMobi/libmobi-0.12.tar.gz"
expected=9a6fb2c56b916f8fa8b15e0c71008d908109508c944ea1d297881d4e277bf7e7
printf '%s  %s\n' "$expected" "$archive" | shasum -a 256 -c
build="$(mktemp -d)"
trap 'rm -rf "$build"' EXIT
tar -xzf "$archive" -C "$build"
cd "$build/libmobi-0.12"

flags=(-std=gnu11 -O2 -DUSE_XMLWRITER -DUSE_MINIZ -DHAVE_STRDUP -DHAVE_ATTRIBUTE_NORETURN
       -DMOBI_INLINE=inline '-DPACKAGE_VERSION="0.12"' -DMINIZ_NO_ZLIB_COMPATIBLE_NAMES= -Isrc)
sources=(src/{buffer,compression,debug,index,memory,meta,parse_rawml,read,structure,util,write,opf,xmlwriter,miniz}.c
         tools/{common,mobitool}.c)

case "${1:-mac}" in
    mac)
        clang="${KINDLE_CLANG:-$(xcrun --find clang)}"
        sdk="${KINDLE_SDK:-$(xcrun --show-sdk-path)}"
        lipo="${KINDLE_LIPO:-$(xcrun --find lipo)}"
        for arch in arm64 x86_64; do
            "$clang" -arch "$arch" -isysroot "$sdk" -mmacosx-version-min=11.0 \
                -DHAVE_GETOPT "${flags[@]}" "${sources[@]}" -o "$build/mobitool-$arch"
        done
        output="$repo/src/LazyCat/runtimes/osx/native/mobitool"
        "$lipo" -create "$build/mobitool-arm64" "$build/mobitool-x86_64" -output "$output"
        codesign -s - -f "$output"
        ;;
    win-x64)
        "${KINDLE_ZIG:-zig}" cc -target x86_64-windows-gnu -Wno-date-time -Wno-macro-redefined "${flags[@]}" "${sources[@]}" \
            tools/win32/getopt.c -o "$build/mobitool.exe"
        install -m 755 "$build/mobitool.exe" "$repo/src/LazyCat/runtimes/win-x64/native/mobitool.exe"
        ;;
    *) printf 'Usage: %s [mac|win-x64]\n' "$0" >&2; exit 2 ;;
esac
