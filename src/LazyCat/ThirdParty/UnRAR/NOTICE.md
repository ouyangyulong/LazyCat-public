# Official UnRAR native readers

## macOS component — 2026-10-25

- Source: https://www.rarlab.com/rar/unrarsrc-7.3.1.tar.gz , linked from https://www.rarlab.com/rar_add.htm . Unmodified UnRAR 7.30 beta 1, DLL API 10.
- Source SHA-256: `634900842a3737d9cc15bbcc71d4c74cc713437e0bca296a573424fe5f2660ab`.
- Component: `runtimes/osx/native/libunrar.dylib`, universal arm64 / x86_64, macOS 11 deployment target. Built with Apple clang 21 from CommandLineTools, linked only to system libc++ / libSystem, ad-hoc signed locally.
- Component SHA-256: `2c00251c70161d5b5d29aa3f89615245cdcb609df261752b01b39e0751ce5e1c` (the compiler / signing environment may change a rebuild's hash).
- Rebuild: `sh scripts/build-unrar-mac.sh`; uses the pinned source hash and leaves source/build files in ignored work storage. Ordinary LazyCat builds use the bundled component and need no C++ toolchain.
- Full source distribution license: `source-license.txt`, copied from the official source, with trailing whitespace normalized. Sources were not modified; only official `make lib` compiler/linker arguments were supplied. The library is used solely for read-only archive testing and bounded memory data callbacks, never RAR creation or disk extraction.
- Mac uses the Unix SDK's packed UTF-32 wchar_t fields and password callbacks. Native cancellation, output/replay/dictionary limits, CRC/BLAKE2 verification and per-request handle ownership remain shared with Windows.
- arm64 native decoding was exercised on macOS 27.0.1. The x86_64 slice was cross-compiled and inspected, without an Intel runtime test. The source remains a beta release.

## Windows component (unchanged)

Copyright Alexander Roshal. The accompanying `license.txt` contains the SDK DLL license terms, with trailing whitespace normalized.

- Official SDK index: https://www.rarlab.com/rar_add.htm
- Download used: https://www.rarlab.com/rar/unrardll-730b1.exe
- Version: 7.30 beta 1, file version 7.30.1, DLL API 10.
- Bundled component: `runtimes/win-x64/native/UnRAR64.dll`.
- SHA-256: `4E71AE10CDBE3C46CC148F119E606FC61A37DEF4AAF910365936E1F2E108C208`.
- Authenticode: valid win.rar GmbH signature when acquired and verified on 2026-10-24.
- Windows x64 encrypted RAR5 in-memory reads use this DLL; Mac uses the separate component above. Metadata and other formats retain their existing readers. No DLL disk extraction or native overwrite behavior is used.
- The wrapper uses RAR_TEST and data/password callbacks, bounds member output and solid replay, refuses volumes and large dictionaries, and closes each native handle. The module remains loaded once for the process lifetime.
- The SDK is a beta release. Platforms other than Windows x64 and the supplied Mac architectures retain the unsupported encrypted-RAR5 behavior.
