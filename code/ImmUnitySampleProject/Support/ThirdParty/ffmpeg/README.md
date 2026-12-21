# Windows camera encoder

IMM runs FFmpeg as a separate executable for H.264 and AAC MP4 export.
The Windows x64 binary is from [Open Brush revision bc2ca768](https://github.com/icosa-foundation/open-brush/tree/bc2ca7680b8a94f67257eca5a230fb9466fb0136/Support/ThirdParty/ffmpeg).
Its SHA-256 is `e67943fbc6557f8ef90c972ce3196d00d84feba9e2265e6d34beae3551c7fb3b`.
FFmpeg 9.0.2 was built with GPL support, x264, x265 and zlib. See
`licenses/` for the license texts. The adapted build scripts are from
Open Brush under the Apache License 2.0.

## Source and build

The [IMM source repository](https://github.com/icosa-mirror/IMM/tree/main/code/ImmUnitySampleProject/Support/ThirdParty/ffmpeg)
includes the source archives under `sources/`. Use the same revision as
the editor distribution. The archives are also available upstream.

1. [FFmpeg 9.0.2](https://ffmpeg.org/releases/ffmpeg-9.0.2.tar.xz)
2. [MSYS2 x264 r3161 a354f11](https://repo.msys2.org/mingw/sources/mingw-w64-x264-0.164.r3161.a354f11-3.src.tar.zst)
3. [MSYS2 x265 4.1-2](https://repo.msys2.org/mingw/sources/mingw-w64-x265-4.1-2.src.tar.zst)
4. [MSYS2 zlib 1.3.1-1](https://repo.msys2.org/mingw/sources/mingw-w64-zlib-1.3.1-1.src.tar.zst)

For a Windows rebuild, run `./BuildFfmpeg.ps1` with MSYS2 installed.
The wrapper installs current MinGW64 dependencies. To use the archived
versions, build each MSYS2 source package with its included PKGBUILD
using `makepkg-mingw` in a MINGW64 shell, install the resulting packages,
then run `bash ./BuildFfmpeg.sh` directly. The original compiler was
MSYS2 GCC 15.1.0 Rev5. The configure options are in the shell script.
When updating the binary, update its source archives, notices and digest
in the same change.
