# MusicBurner

**English** · [Español](README.es.md)

A portable Windows app for **audio CDs**: burn them with CD-Text, play them, and rip them to FLAC or MP3.

- **Burn** Red Book audio CDs in Disc-At-Once from MP3, FLAC, WAV and WMA files, with CD-Text that car stereos and
  hi-fi players can show. The disc is verified bit for bit after burning.
- **Play** any audio CD (burned or pressed) through the PC's sound output, with Intro scan and Across changes modes to
  check track starts and transitions.
- **Rip** audio CDs to FLAC or MP3 with read offset correction and two reads per track, names from MusicBrainz or the
  disc's CD-Text, and cover art from the Cover Art Archive.

One self-contained `MusicBurner.exe`, no installer, no administrator rights, interface in English and Spanish.

> For everything else (how each mode works, options, file formats, architecture, building the native libraries,
> testing and known hardware findings) see the **[complete guide](docs/GUIDE.md)**.

## Requirements

- Windows 10 or 11, x64.
- A CD/DVD writer (internal or USB). Burning needs a drive with SAO and R-W subchannel support for CD-Text.
- CD-R or CD-RW media. The real capacity, Mini CD included, is read from the disc's ATIP.

## Download and run

1. Get `MusicBurner.exe` from a release, or build it (below).
2. Put it in any folder you can write to and run it. Settings are kept in `MusicBurner.settings.json` next to the exe
   (or under `%APPDATA%\MusicBurner` if that folder is read-only).
3. Windows SmartScreen warns on first run because the exe is not signed yet (see
   [code signing](docs/CODE_SIGNING_POLICY.md)).

Command line:

```
MusicBurner [--demo] [--diag]
  --demo   Runs with a simulated recorder (nothing is written to any disc).
  --diag   Writes a diagnostic log to %LOCALAPPDATA%\MusicBurner\logs (also MUSICBURNER_DIAG=1).
```

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) and PowerShell 7.

```powershell
dotnet build MusicBurner.sln -c Release
dotnet test MusicBurner.sln -c Release
pwsh scripts/publish-win.ps1   # writes out/win-x64/MusicBurner.exe
```

The FFmpeg (LGPL) and miniaudio DLLs are prebuilt and checked in; their reproducible build scripts are in
[`native/`](native). See the guide for details.

## Status

Version 1.0.0, Windows only. Tested on real hardware with an HL-DT-ST GU90N USB drive. A Linux port with the same
interface is planned; the shared projects already build and pass their tests on Linux in CI.

## Code signing

Once the project is accepted by the SignPath Foundation, release builds will be signed: free code signing
provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).
See the [code signing policy](docs/CODE_SIGNING_POLICY.md), with its team roles and privacy statement.

## License

MusicBurner is free software under the **GNU General Public License v3.0 or later** ([LICENSE](LICENSE)).
It embeds third-party components under their own licenses (FFmpeg and LAME under LGPL, TagLib# under LGPL, Avalonia
and others under MIT, fonts under OFL); see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
