# Minimal LGPL FFmpeg (spec §5, §10)

MusicBurner decodes MP3, FLAC, WAV and WMA with its own minimal FFmpeg build:
`avutil`, `avcodec`, `avformat` and `swresample` only, no `avfilter`, no programs,
no network, no GPL or nonfree code. For CD ripping (cd-rip spec §6.3) the build also
has the FLAC encoder and the MP3 encoder of LAME (`libmp3lame`, LGPL), linked
statically into `avcodec`, plus the `flac` and `mp3` muxers.

## Pinned version

| Item | Value |
|---|---|
| FFmpeg | **9.0.3** (latest 9.0.x on 2026-12-04) |
| Source | https://ffmpeg.org/releases/ffmpeg-9.0.3.tar.xz (official release tarball) |
| SHA256 | `ca9648b3add91f598ae8fecdddc18d8e58adc210efff22fd14a3ed39664aa7da` |
| PGP | signature `ffmpeg-9.0.3.tar.xz.asc` verified, `VALIDSIG FCF986EA15E6E293A5644F10B4322F04D67658D8` (FFmpeg release signing key, as published on https://ffmpeg.org/download.html) |
| LAME | **3.100** (libmp3lame, LGPL-2.0-or-later), static, inside `avcodec-63.dll` |
| LAME source | https://downloads.sourceforge.net/project/lame/lame/3.100/lame-3.100.tar.gz |
| LAME SHA256 | `ddfe36cab873794038ae2c1210557ad34857a4b6bdc515785d1da9e175b1da1e` (LAME publishes no signatures; hash checked against a second source, Debian `lame_3.100-6.dsc`: `lame_3.100.orig.tar.gz`, same hash, 1 524 133 bytes) |
| Bindings | FFmpeg.AutoGen 9.0.1.1 (`Directory.Packages.props`): FFmpeg 9.0.x, library majors avutil 61, avcodec 63, avformat 63, swresample 7 |
| Toolchain | Ubuntu-26.04 (WSL): gcc-mingw-w64-x86-64-win32 13.2.0-6ubuntu1+26.1, mingw-w64-x86-64-dev 13.0.0-2ubuntu1, binutils-mingw-w64-x86-64 2.45.90.20260125-1ubuntu1+13.3, nasm 3.01-1 |
| License | `FFMPEG_LICENSE "LGPL version 2.1 or later"` (checked by the script and by `FfmpegLoaderTests`) |

The FFmpeg major must follow the FFmpeg.AutoGen major: when AutoGen is bumped, bump
`FFMPEG_VERSION`/`FFMPEG_SHA256` in the script and rebuild.

FFmpeg.AutoGen 9.x is MIT-licensed (its `LICENSE.txt`; earlier versions were LGPL-3.0).

## Build

From the repository root on Windows:

```
wsl -d Ubuntu-26.04 -- bash native/ffmpeg/build-win-x64.sh
```

The script:

1. Downloads the FFmpeg tarball and its `.asc`, and the LAME tarball, into
   `~/mb-ffmpeg-build` (Linux-local, for speed).
2. Verifies the FFmpeg PGP signature against the pinned key fingerprint and the pinned
   SHA256, and the LAME tarball against its pinned SHA256.
3. Builds LAME as a static library with the same MinGW toolchain
   (`--host=x86_64-w64-mingw32 --enable-static --disable-shared --disable-frontend --disable-decoder CFLAGS=-O2`)
   into `~/mb-ffmpeg-build/lame-win-x64`. `CFLAGS=-O2` is explicit because LAME 3.100's
   configure does not recognise GCC 13 and would otherwise build without optimisation.
4. Configures FFmpeg with the component flags of the task brief, verbatim:
   `--disable-everything --disable-gpl --disable-nonfree --disable-programs --disable-avfilter --disable-network --enable-shared --enable-decoder=mp3float,mp3,flac,pcm_s16le,pcm_s24le,pcm_s32le,pcm_f32le,wmav1,wmav2,wmapro,wmalossless --enable-demuxer=mp3,flac,wav,asf --enable-parser=mpegaudio,flac --enable-protocol=file --enable-swresample`
   plus:
   - `--enable-libmp3lame --enable-encoder=flac,libmp3lame --enable-muxer=flac,mp3`
     with `--extra-cflags=-I../lame-win-x64/include --extra-ldflags=-L../lame-win-x64/lib`
     (CD rip; the LAME paths are relative to the build folder so no home path is embedded);
   - `--enable-decoder=pcm_u8,pcm_s16be,pcm_s24be,pcm_f64le,pcm_alaw,pcm_mulaw`: more WAV
     variants (controller ruling; spec §5 says `pcm_*`);
   - `--disable-avdevice --disable-swscale`: spec §5 lists only avcodec, avformat, avutil, swresample;
   - `--disable-static --disable-doc --disable-debug`;
   - `--disable-autodetect --enable-w32threads --pkg-config=false`: no accidental host or
     sysroot libraries, Windows-native threads (no `libwinpthread-1.dll`);
   - `--prefix=/ffmpeg` (installed with `DESTDIR`): the prefix is embedded in the DLLs
     (`avcodec_configuration()`), so it must not contain a local home path;
   - cross block: `--enable-cross-compile --cross-prefix=x86_64-w64-mingw32- --arch=x86_64 --target-os=mingw32 --extra-ldflags='-static-libgcc -Wl,--no-insert-timestamp'`.
5. Fails if `config.h` is not LGPL-2.1+ or enables GPL/GPLv3/nonfree.
6. Builds with `SOURCE_DATE_EPOCH=1795843130` (2026-11-28, release signature time),
   `TZ=UTC`, `LC_ALL=C`, strips, and fails unless every PE header carries that fixed
   timestamp.
7. Writes `BUILDINFO-win-x64.txt` (committed: version, hashes, toolchain package
   versions, configure line, per-DLL size/SHA256/imports) and fails if any DLL imports
   something other than KERNEL32, msvcrt, bcrypt, `api-ms-win-*` or the FFmpeg DLLs.
8. Copies the DLLs to `src/MusicBurner.Audio/runtimes/win-x64/native/` (committed),
   replacing only the four FFmpeg DLLs (`mbaudio.dll` in the same folder is untouched).

The build is bit-reproducible: two consecutive clean builds produce identical SHA256 for
all four DLLs (the hashes are in `BUILDINFO-win-x64.txt`).

Requires the **win32** thread-model MinGW compiler (the script checks it).
For linux-x64 (port), copy the script and replace only the `TARGET_FLAGS` block and the
output names (`lib*.so.N`); `FfmpegLoader` already maps library names per OS.

## Output (2026-12-07 build, with FLAC encoder and LAME)

| DLL | Bytes | Imports |
|---|---:|---|
| `avutil-61.dll` | 1 034 240 | KERNEL32, msvcrt, bcrypt |
| `swresample-7.dll` | 139 264 | KERNEL32, msvcrt, avutil-61 |
| `avcodec-63.dll` | 1 053 696 | KERNEL32, msvcrt, avutil-61 |
| `avformat-63.dll` | 433 152 | KERNEL32, msvcrt, avcodec-63, avutil-61 |
| **Total** | **2 660 352** (~2.5 MiB) | |

`msvcrt.dll` is the Windows system C runtime (MinGW default). libgcc is linked
statically; there is no libwinpthread dependency.

The DLLs are committed as regular binary files (`.gitattributes`: `*.dll binary`), not LFS.

## Loading (`FfmpegLoader`)

Option **(b)** of spec §5: the DLLs keep their upstream names and `ffmpeg.RootPath` is
set to the first directory containing all four, searched in
`AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES")` and then `AppContext.BaseDirectory`.
FFmpeg.AutoGen then loads each library by full path, dependencies first.

`MusicBurner.Audio.csproj` copies the DLLs flat into the output (and publish) folder of
every referencing project, so `dotnet test` finds them in `AppContext.BaseDirectory`.

Single-file self-extract publish (`PublishSingleFile` + `IncludeNativeLibrariesForSelfExtract`):
the DLLs are bundled and extracted to `%TEMP%\.net\<app>\<id>\`. The host only adds that
folder to `NATIVE_DLL_SEARCH_DIRECTORIES` when the app's `deps.json` lists at least one
native asset. The Avalonia app does (SkiaSharp, HarfBuzzSharp, ANGLE), and a test publish
with `SkiaSharp.NativeAssets.Win32` loaded FFmpeg 9.0.3 from the extraction folder.
An app with no NuGet native assets would also need `IncludeAllContentForSelfExtract=true`
(then `AppContext.BaseDirectory` is the extraction folder; also verified).

## LGPL obligations

The FFmpeg libraries are dynamically linked (separate DLLs with upstream names). In the
single-file artifact they are bundled inside the `.exe`; replacing them means swapping
the extracted copies or rebuilding the app from source (the app is GPL-3.0, so its source
is available). `THIRD-PARTY-NOTICES` must state FFmpeg
9.0.3 under LGPL-2.1-or-later, link the source tarball above, and point to this script.
LAME is LGPL-2.0-or-later and is linked statically into `avcodec-63.dll`; replacing that
DLL replaces LAME too, so the same mechanism covers it. `THIRD-PARTY-NOTICES` lists LAME
3.100 with its source tarball.
