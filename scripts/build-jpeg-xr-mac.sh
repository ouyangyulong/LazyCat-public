#!/bin/sh
set -eu
project_root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
build_root=${1:-"$project_root/work/jpeg-xr-mac-build"}
mkdir -p "$build_root"
build_root=$(CDPATH= cd -- "$build_root" && pwd)
if [ -z "${DEVELOPER_DIR:-}" ] && [ -d /Library/Developer/CommandLineTools ]; then
    DEVELOPER_DIR=/Library/Developer/CommandLineTools
    export DEVELOPER_DIR
fi
revision=ddda911f389362fc33ba3babf223ce912f3cc909
archive="$build_root/jxrlib-$revision.tar.gz"
if [ ! -f "$archive" ]; then
    curl -fL --retry 2 --connect-timeout 15 --max-time 120 \
        "https://codeload.github.com/mircomir/jxrlib/tar.gz/$revision" -o "$archive"
fi
printf '%s  %s\n' ad4f4dd326fc0254ad5619a351eef668c8e4f1bd0623b8aaa7e90b281f2440b7 "$archive" | shasum -a 256 -c -
printf '%s\n' _lazycat_jxr_open _lazycat_jxr_close _lazycat_jxr_profile _lazycat_jxr_decode > "$build_root/exports.txt"
for architecture in arm64 x86_64; do
    source_root=$(mktemp -d "$build_root/$architecture.XXXXXX")
    tar -xzf "$archive" -C "$source_root"
    source_root="$source_root/jxrlib-$revision"
    # patch expects LF; upstream glue source uses CRLF.
    perl -pi -e 's/\r$//' "$source_root/jxrgluelib/JXRGlueJxr.c"
    (cd "$source_root" && patch -p1 < "$project_root/native/JpegXr/context-cleanup.patch")
    make -C "$source_root" -j4 CC="clang -arch $architecture -mmacosx-version-min=11.0" \
        CFLAGS='-I. -Icommon/include -Iimage/sys -D__ANSI__ -DNDEBUG -DDISABLE_PERF_MEASUREMENT -fPIC -O2 -std=c11 -Wno-deprecated-declarations'
    clang -arch "$architecture" -mmacosx-version-min=11.0 -dynamiclib -O2 -std=c11 -D__ANSI__ -DNDEBUG \
        -I"$source_root/common/include" -I"$source_root/image/sys" -I"$source_root/jxrgluelib" \
        "$project_root/native/JpegXr/lazycat_jxr.c" "$source_root/build/libjxrglue.a" "$source_root/build/libjpegxr.a" \
        -Wl,-install_name,@rpath/liblazycatjxr.dylib -Wl,-exported_symbols_list,"$build_root/exports.txt" \
        -framework CoreGraphics -framework CoreFoundation -o "$build_root/$architecture.dylib"
done
destination="$project_root/src/LazyCat/runtimes/osx/native/liblazycatjxr.dylib"
mkdir -p "$(dirname -- "$destination")"
lipo -create "$build_root/arm64.dylib" "$build_root/x86_64.dylib" -output "$build_root/liblazycatjxr.dylib"
codesign -s - --force "$build_root/liblazycatjxr.dylib"
cp "$build_root/liblazycatjxr.dylib" "$destination"
lipo -info "$destination"
shasum -a 256 "$destination"
