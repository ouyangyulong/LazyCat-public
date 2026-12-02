#!/bin/sh
# Rebuild the bundled universal library from unmodified official UnRAR sources.
set -eu
project_root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
build_root=${1:-"$project_root/work/unrar-mac-build"}
mkdir -p "$build_root"
build_root=$(CDPATH= cd -- "$build_root" && pwd)
if [ -z "${DEVELOPER_DIR:-}" ] && [ -d /Library/Developer/CommandLineTools ]; then
    DEVELOPER_DIR=/Library/Developer/CommandLineTools
    export DEVELOPER_DIR
fi
archive="$build_root/unrarsrc-7.3.1.tar.gz"
if [ ! -f "$archive" ]; then
    curl -fL --retry 2 --connect-timeout 15 --max-time 120 \
        https://www.rarlab.com/rar/unrarsrc-7.3.1.tar.gz -o "$archive"
fi
printf '%s  %s\n' 634900842a3737d9cc15bbcc71d4c74cc713437e0bca296a573424fe5f2660ab "$archive" | shasum -a 256 -c -
for architecture in arm64 x86_64; do
    source_root=$(mktemp -d "$build_root/$architecture.XXXXXX")
    tar -xzf "$archive" -C "$source_root"
    make -C "$source_root/unrar" -j4 lib \
        CXX="clang++ -arch $architecture -mmacosx-version-min=11.0" \
        LDFLAGS='-pthread -Wl,-install_name,@rpath/libunrar.dylib'
    cp "$source_root/unrar/libunrar.so" "$build_root/$architecture.dylib"
done
destination="$project_root/src/LazyCat/runtimes/osx/native/libunrar.dylib"
mkdir -p "$(dirname -- "$destination")"
lipo -create "$build_root/arm64.dylib" "$build_root/x86_64.dylib" -output "$build_root/libunrar.dylib"
codesign -s - --force "$build_root/libunrar.dylib"
cp "$build_root/libunrar.dylib" "$destination"
lipo -info "$destination"
shasum -a 256 "$destination"
