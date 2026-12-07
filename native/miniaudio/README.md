# miniaudio playback shim (CD player spec §6.4, §6.6)

The CD player sends PCM to the default output device through `mbaudio.dll`, a thin C shim
(`mbaudio.c`) over miniaudio's `ma_device`. The managed side (`MiniaudioOutput`) only calls
the shim's exports; it never maps miniaudio structures, which change between versions.

## Pinned version

| Item | Value |
|---|---|
| miniaudio | **0.11.26** (latest 0.11.x release on 2026-12-06, published 2026-10-31) |
| Source | https://github.com/mackron/miniaudio/archive/refs/tags/0.11.26.tar.gz (tag tarball of the official repository) |
| SHA256 | `838ba55a21c9142adf7b76bdc4351e5cd8b7ae128f46b25ec25f94ae9969c600` |
| Toolchain | Ubuntu-26.04 (WSL): gcc-mingw-w64-x86-64-win32 13.2.0-6ubuntu1+26.1, mingw-w64-x86-64-dev 13.0.0-2ubuntu1, binutils-mingw-w64-x86-64 2.45.90.20260125-1ubuntu1+13.3 (same as FFmpeg) |
| License | public domain (Unlicense) or MIT No Attribution, at your choice (`LICENSE` in the tarball) |

miniaudio does not sign its releases, so only the SHA256 is checked. The tarball is the
one GitHub generates for the tag; if GitHub ever regenerates it with different bytes, the
script stops with a SHA256 mismatch: compare the extracted `miniaudio.h` with the SHA256
recorded in `BUILDINFO-win-x64.txt` before updating the pin.

To update miniaudio, change `MINIAUDIO_VERSION`, `MINIAUDIO_SHA256` and `SOURCE_DATE_EPOCH`
in the script, rebuild, and update `PinnedVersion` in `MiniaudioOutputTests`.

## Shim API (`mbaudio.c`, cdecl)

```c
typedef void (*mbp_fill_fn)(void* user, int16_t* frames, uint32_t frameCount);
typedef void (*mbp_notify_fn)(void* user, int event); /* 1 = device lost */
int  mbp_open(int nullBackend, mbp_fill_fn fill, mbp_notify_fn notify, void* user, void** handle);
int  mbp_start(void* handle);
int  mbp_stop(void* handle);
void mbp_close(void* handle);
const char* mbp_version(void);   /* MA_VERSION_STRING */
```

- `mbp_open`: `ma_device_type_playback`, `ma_format_s16`, 2 channels, 44 100 Hz, default
  device, shared mode. `nullBackend = 1` uses `ma_backend_null` (tests, no sound card).
- `fill` runs on miniaudio's real-time thread and must fill `frameCount * 2` samples.
- `mbp_open` uses `ma_performance_profile_conservative` (100 ms periods): latency does not
  matter for a CD player, and a larger device buffer absorbs GC and scheduler stalls of the
  managed `fill`.
- A `ma_device_notification_type_stopped` that the app did not request (`mbp_stop`,
  `mbp_close`) is only a candidate loss: miniaudio 0.11.26 (WASAPI) follows a default-device
  change by stopping the device, rerouting it (`rerouted`) and starting it again (`started`),
  see `ma_IMMNotificationClient_OnDefaultDeviceChanged`. A watcher thread calls
  `notify(user, 1)` (device lost) only when neither `started` nor `rerouted` follows within
  2 s. `mbp_close` joins that thread: no `notify` call follows it.
- `mbp_stop` returns when miniaudio's worker thread has stopped: no `fill` call is in
  progress afterwards.
- Return values are `ma_result`: 0 = success.

## Build

From the repository root on Windows:

```
wsl -d Ubuntu-26.04 -- bash native/miniaudio/build-win-x64.sh
```

The script:

1. Downloads the tarball into `~/mb-miniaudio-build` and verifies the pinned SHA256
   (a mismatching tarball is deleted). Checks that `miniaudio.h` reports the pinned version.
2. Compiles, with the command of the task brief:
   `x86_64-w64-mingw32-gcc -O2 -shared -static-libgcc -Wl,--no-insert-timestamp -DMA_NO_DECODING -DMA_NO_ENCODING -DMA_NO_GENERATION -o mbaudio.dll mbaudio.c`
   (`mbaudio.c` defines `MINIAUDIO_IMPLEMENTATION` and includes `miniaudio.h`), then
   `strip --strip-unneeded`.
3. Builds with `SOURCE_DATE_EPOCH=1793418231` (2026-10-31T03:43:51Z, release publication),
   `TZ=UTC`, `LC_ALL=C`, and fails unless the PE header carries that fixed timestamp.
4. Fails unless the exports are exactly the five `mbp_*` functions (only `MBP_API`
   functions are `dllexport`, so miniaudio's own symbols are not exported) and the imports
   are only KERNEL32, msvcrt or `api-ms-win-*`. miniaudio loads the audio APIs (WASAPI,
   ole32, ...) at run time with `LoadLibrary`.
5. Writes `BUILDINFO-win-x64.txt` (committed: version, hashes, toolchain, command,
   exports, imports) and copies `mbaudio.dll` to
   `src/MusicBurner.Audio/runtimes/win-x64/native/` (committed).

The build is bit-reproducible: two consecutive clean builds produce the same SHA256.

For linux-x64 (port), copy the script and replace only the target block (the compile
command, `-fPIC`, output `libmbaudio.so`) and the import check; `MiniaudioLoader` already
maps the library name per OS.

## Output (2026-12-06 build, final review fixes)

| File | Bytes | Exports | Imports |
|---|---:|---|---|
| `mbaudio.dll` | 330 123 | `mbp_close`, `mbp_open`, `mbp_start`, `mbp_stop`, `mbp_version` | KERNEL32, msvcrt |

## Loading (`MiniaudioLoader`)

Same search order as `FfmpegLoader`: the first directory containing `mbaudio.dll` among
`AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES")` and then `AppContext.BaseDirectory`.
The DLL is loaded by full path, and `NativeLibrary.SetDllImportResolver` maps the
`mbaudio` P/Invokes of `MusicBurner.Audio` to it. `MusicBurner.Audio.csproj` copies it flat
into the output and publish folders with the FFmpeg DLLs (same `runtimes\win-x64\native\*.dll`
item), so it is bundled in the single-file executable and extracted with them.
