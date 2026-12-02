# libmobi 0.12

LazyCat runs the upstream `mobitool` command in a separate process to reconstruct a private reading package or read an embedded cover. The bundled executables use unmodified libmobi 0.12 source and build without encryption support. The included miniz implementation is used by the worker.

- Upstream release and source archive. [libmobi v0.12](https://github.com/bfabiszewski/libmobi/releases/tag/v0.12)
- Corresponding source. `libmobi-0.12.tar.gz` accompanies the executable. SHA-256 `9a6fb2c56b916f8fa8b15e0c71008d908109508c944ea1d297881d4e277bf7e7`.
- Licenses. `LGPL-3.0.txt` and `GPL-3.0.txt` accompany the upstream source and the executables. Original notices for bundled code are included in the source archive.
- Build. From the LazyCat source tree run `scripts/build-libmobi.sh mac` with Xcode command line tools or `scripts/build-libmobi.sh win-x64` with Zig 0.15.2. The macOS executable contains arm64 and x86_64 slices. The Windows executable targets x86_64.
