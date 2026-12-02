# JPEG XR on macOS

LazyCat bundles `runtimes/osx/native/liblazycatjxr.dylib`, a read-only adapter for
[mircomir/jxrlib](https://github.com/mircomir/jxrlib), version 1.4.4 at revision
`ddda911f389362fc33ba3babf223ce912f3cc909`. Microsoft and subsequent contributors'
BSD license is reproduced in `LICENSE.txt` and must accompany distributions.

- Pinned source: <https://codeload.github.com/mircomir/jxrlib/tar.gz/ddda911f389362fc33ba3babf223ce912f3cc909>
- Source archive SHA-256: `ad4f4dd326fc0254ad5619a351eef668c8e4f1bd0623b8aaa7e90b281f2440b7`
- Bundled binary SHA-256: `2b07921b23511003a504a3357be79fc2da1506302e7538a9966d9ea3c210d5f3`
- Architectures: arm64 and x86_64; deployment target macOS 11. Only arm64 was exercised on hardware.
- Uses Apple's system CoreGraphics/CoreFoundation frameworks for CMYK conversion.
- Ad-hoc signed for local loading; this is not application signing or notarization.

Rebuild from the repository root with `sh scripts/build-jpeg-xr-mac.sh` (Apple C
compiler, make, curl, patch and network required). The script verifies the pinned
archive and applies `native/JpegXr/context-cleanup.patch`. This local modification
releases unfinished decoder contexts on cancellation and checks writes against
the actual band allocation rather than a virtual full-frame pointer. Bounds
checks remain enabled for RGB, gray and color expansion paths. The C adapter is
`native/JpegXr/lazycat_jxr.c`; it exports four read-only entry points. Codec tools are
not shipped or invoked by LazyCat, and users do not need Homebrew or a separate codec.

LazyCat decodes seekable streams in memory, including archive members, without
extracting temporary PNG/TIFF files. The decoder chooses native 1/2/4/8/16 scale,
converts bands to premultiplied BGRA, applies container orientation and bounded
ICC profiles, then uses the normal reading/thumbnail pipeline. The properties panel reads
source dimensions and DPI through the same adapter without decoding pixels. CMYK uses its ICC
profile when valid, otherwise the system default CMYK space. Display output is
8-bit sRGB/SDR; this does not provide HDR display or lossless image conversion.
Unconvertible pixel formats (including arbitrary multichannel data) fail through
the existing image failure page.

Archive sources retain the existing 100-million-pixel limit. Additional limits
are 512 MiB for the native-resolution display buffer, 64 MiB for a scratch band,
4 MiB for ICC data and 256 MiB per upstream allocation. These are individual
limits, not an aggregate process memory guarantee. Each request owns and closes
its codec, stream callbacks and pixel buffers. Windows continues to use WIC.
