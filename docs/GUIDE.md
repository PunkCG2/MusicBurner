# MusicBurner — Complete guide

Version 1.0.0 · Windows 10/11 x64 · GPL-3.0-or-later

This guide covers everything about MusicBurner: what it does, how to use each mode, its options and files, how it is
built and tested, and what was learned on real hardware. The design documents it summarizes (in Spanish) are in
[`docs/superpowers/specs/`](superpowers/specs):

- [`2026-12-04-musicburner-design.md`](superpowers/specs/2026-12-04-musicburner-design.md): main design (burning).
- [`2026-12-06-cd-player-design.md`](superpowers/specs/2026-12-06-cd-player-design.md): CD player.
- [`2026-12-06-cd-rip-design.md`](superpowers/specs/2026-12-06-cd-rip-design.md): CD ripping.

## Contents

1. [What MusicBurner is](#1-what-musicburner-is)
2. [Installing and running](#2-installing-and-running)
3. [The window](#3-the-window)
4. [Burn mode](#4-burn-mode)
5. [Play mode](#5-play-mode)
6. [Rip mode](#6-rip-mode)
7. [Options](#7-options)
8. [Files the app reads and writes](#8-files-the-app-reads-and-writes)
9. [Troubleshooting and diagnostics](#9-troubleshooting-and-diagnostics)
10. [Architecture](#10-architecture)
11. [How burning works](#11-how-burning-works)
12. [How playing works](#12-how-playing-works)
13. [How ripping works](#13-how-ripping-works)
14. [Building](#14-building)
15. [Testing](#15-testing)
16. [Hardware findings](#16-hardware-findings)
17. [Licenses](#17-licenses)
18. [Roadmap](#18-roadmap)

---

## 1. What MusicBurner is

A desktop app for **audio CDs (Red Book / CD-DA)**, not data discs. It has three modes in one window:

| Mode | What it does |
|---|---|
| **Burn** | Writes an audio CD in Disc-At-Once from MP3, FLAC, WAV and WMA files, with CD-Text, then verifies it. |
| **Play** | Plays any audio CD through the PC's sound output, with Intro scan and Across changes checks. |
| **Rip** | Archives an audio CD to FLAC or MP3 with offset correction and double reads, named from MusicBrainz or CD-Text. |

Design goals:

- The burned disc plays correctly in any CD player, without cutting the start of track 1.
- CD-Text shows on players that can read it (car stereos, hi-fi).
- No disc is wasted without a clear warning first (over time, CD-Text over capacity, invalid characters, a drive
  without CD-Text).
- One portable executable: no installer, no external programs, no administrator rights.

Not in scope: data CDs, MP3-CDs, DVD/Blu-ray, multisession or CD-Extra burning, DRM-protected WMA files, installer or
Explorer integration, auto-update.

## 2. Installing and running

1. Copy `MusicBurner.exe` to any folder you can write to and run it. There is nothing to install.
2. Windows SmartScreen warns on the first run because the exe is not signed. Choose "Run anyway".
3. The first start is a little slower: the single-file exe extracts its native libraries (FFmpeg, miniaudio, Skia) to
   a cache folder.

**Command line**

```
MusicBurner [--demo] [--diag]
  --demo   Runs with a simulated recorder (nothing is written to any disc).
  --diag   Writes a diagnostic log to %LOCALAPPDATA%\MusicBurner\logs (also MUSICBURNER_DIAG=1).
  --help   Prints this help (also -h, /?).
```

**Language.** The interface is in Spanish when Windows uses a Spanish culture (`es-*`) and in English otherwise. It can
be changed in Options.

## 3. The window

From top to bottom:

1. **LCD panel.** Shows the state of the current mode. Its face changes with the mode (Burn, Play, Rip). In Play and
   Rip it also holds the mode's controls (transport keys, format and quality chips).
2. **Mode selector** `Burn` / `Play` / `Rip`. Locked while a burn, erase, verification or rip is running.
3. **Album header and track table** of the current mode.
4. **Action bar** with the mode's buttons.
5. **Bottom bar**: `Options`, the `Project` menu, and the drive status (click it to open Options).

The app always starts in Burn mode. The native Windows title bar is used. Two themes (dark by default, and light); the
LCD looks the same in both. The LCD color and the accent color can be changed.

## 4. Burn mode

### 4.1 Building the track list

- Add files by dragging files or folders onto the window, or with **+ Add**. Supported: MP3, FLAC, WAV, WMA (DRM files
  are refused with a warning). Up to 4 files are read at once, in order.
- Reorder tracks by dragging rows. Remove them with **Delete** (context menu).
- Limits: at most 99 tracks, each at least 4 seconds. Breaking a limit blocks REC with a message.

### 4.2 Album header and metadata

The header holds the disc fields: album title, performer, composer, songwriter, arranger, message and genre.

- **Inheritance.** An empty track cell inherits the header's value and shows it in gray italics. A value of its own
  shows in normal style. Clearing the cell makes it inherit again.
- **Multiple selection** (Shift/Ctrl + click) offers: Fill down (**Ctrl+D**), Apply value to selection…, Copy album
  performer, and Clear field. These are one-off copies.
- Tags are read from the files: ID3 (MP3), Vorbis comments (FLAC) and ASF (WMA). The disc value is the most common
  value among the tracks; if the album artist is missing, the artist shared by all tracks is used.
- **Validation.** Characters outside the chosen CD-Text character set are flagged in the cell and transliterated
  ("ō" becomes "o"). Invalid ISRC or UPC/EAN codes stay in the table with a warning but are not burned.

**Tag to CD-Text mapping**

| CD-Text pack | Disc | Track | ID3v2 | Vorbis (FLAC) | ASF (WMA) |
|---|---|---|---|---|---|
| TITLE (0x80) | Album | Title | TALB / TIT2 | ALBUM / TITLE | WM/AlbumTitle / Title |
| PERFORMER (0x81) | Album artist | Artist | TPE2 / TPE1 | ALBUMARTIST / ARTIST | WM/AlbumArtist / Author |
| SONGWRITER (0x82) | — | Lyricist | TEXT | LYRICIST | WM/Writer |
| COMPOSER (0x83) | — | Composer | TCOM | COMPOSER | WM/Composer |
| ARRANGER (0x84) | — | Arranger | TPE4 | ARRANGER | — |
| MESSAGE (0x85) | Message | — | (editable) | — | — |
| GENRE (0x87) | Genre | — | TCON → code | GENRE → code | WM/Genre → code |
| UPC/ISRC (0x8E) | UPC/EAN | ISRC | TSRC | ISRC | WM/ISRC |

### 4.3 Extra fields and saving tags

The **Extra** toggle (off by default) shows fields that do not go to CD-Text: year, comment, label, cover art and
other tags. They are used to write tags back to the files and are saved in the project file.

- **Save tags to files** (Project menu) asks for confirmation, then writes the CD-Text fields and Extra fields in each
  file's own format (ID3v2 keeping its version, Vorbis or ASF). It never runs on its own.
- **Cover art.** With Extra on, the header shows a thumbnail (the chosen image or the first track's embedded cover),
  with "Add art…" (JPEG or PNG) and "Remove". Tracks inherit the album art unless they have their own. A warning shows
  for images over 5 MB; other image formats are refused. Cover art is never part of the disc.

### 4.4 The Burn LCD

- Status line: drive, media type, CD-Text on/off, speed, and the **Copies** field (▲▼ or the mouse wheel).
- Large time `used / capacity`, for example `57:10 / 79:57`.
- Album and artist.
- Minute ruler: small marks every 5 min, numbers every 10 min, and an end mark at the disc's capacity. On a Mini CD the
  scale runs 0–24 with numbers every 4 min.
- Fill bar and a bottom line with CD-Text use (%), track count, initial silence, free time, and the estimated time for
  burning plus verification.

States: `NO DISC`, `CD-RW · ERASE?`, `DISC NOT USABLE`, `OVER +m:ss` (REC blocked), `CD-TEXT OVER` (REC blocked),
`REC nn% · 16x`, `VERIFY nn%`, `VERIFY OK` / `VERIFY ERR n`, `INSERT DISC n/N`, `CLOSE THE TRAY`.

With a project loaded, inserting an audio CD only shows a hint ("audio CD · press Play"). With an empty project, the
app switches to Play.

### 4.5 Burning

1. Insert a blank CD-R or CD-RW. A CD-RW with data can be erased (minimal BLANK, after confirmation).
2. Choose the speed in the speed selector. It lists only the speeds the drive reports for the inserted disc (labels
   "safest", "recommended", "maximum"); the default is 16x or the nearest below.
3. Press **● REC**.

During the burn the tray is locked and editing is blocked. Cancel is possible, with a warning that a CD-R will be
unusable. With several copies, the disc is ejected after each copy and the next one is requested.

**Verification** (on by default) runs after each copy. It re-reads the TOC, the CD-Text and every audio sample, and
compares them with what was sent. The result is `VERIFY OK` or `VERIFY ERR n`, with a per-track report (different
sectors, C2 errors, CD-Text state). If the drive ejects the disc after burning, the app asks to reinsert it.

**Test write (simulation)** writes nothing; afterwards the app checks the disc is still blank. Some drives need the
disc ejected and reinserted after a simulation (see §16).

**After a verified burn**, if "Eject CD when done" (a toggle in the Burn action bar, on by default) is off, the app asks "Listen now?" and switches to Play.

### 4.6 Project files

The **Project** menu: New (**Ctrl+N**), Open (**Ctrl+O**), Save (**Ctrl+S**), Save as (**Ctrl+Shift+S**) and Save tags
to files. A project (`.mbproj`) stores the track list, all metadata (and which values are inherited), per-track pauses,
the burn options and the dither seed. Missing files are marked and can be located. Closing the window, starting a new
project or opening another one asks first when there are unsaved changes.

## 5. Play mode

### 5.1 Controls

- The **transport keys are on the LCD**, under the track bar: previous, back 5 s, play/pause (center), forward 5 s,
  next, and stop at the right end. They are grayed out when there is no disc to play.
- Click or drag the LCD's track bar to seek.
- Double-click a row in the table to play that track.
- Shortcuts in Play mode: **Space** play/pause, **Ctrl+←** / **Ctrl+→** previous/next track.
- The action bar has **Intro scan**, **Across changes** and **Eject**.

### 5.2 Behavior

- A track starts at its index 1, like a CD player, so a cut start is audible.
- The pause before a track counts as the end of the previous track (no negative time).
- **Previous** goes back to the start of the track if more than 3 s have played; otherwise to the previous track.
- **Stop** returns to the start of the selected track. At the end of the disc playback stops and track 1 is selected.
- **Intro scan** plays the first N seconds of each track (10 s by default).
- **Across changes** plays N seconds before and after each track change, through the pause (5 s by default).
- Scan segments are joined directly, with no added silence or fade.
- Data tracks are shown dimmed and are not played. On a mixed disc (CD-Extra), only the audio tracks play.
- CD-Text (title and performer) is shown when the disc has it; otherwise "Track N". On some drives CD-Text takes
  several seconds to arrive; the titles fill in when it does.
- The sound follows the Windows default output device (plugging in headphones moves it). There is no volume control;
  use Windows'.

### 5.3 LCD messages

| Message | Meaning |
|---|---|
| `READ ERR` | The disc could not be read at that point; silence was played there. A disc problem. |
| `SLOW READ` | The drive was still reading (retrying a scratched area) when the buffer ran out; playback paused until the buffer refilled. A disc problem. |
| `BUF` | The buffer ran out with no read in progress. An app problem; it is logged. |
| `NO AUDIO OUTPUT` | No sound device is available; playback is paused. |
| `NOT AN AUDIO CD` / `NO DISC` | The controls are disabled. |

## 6. Rip mode

### 6.1 Screen

- **LCD**: track, read pass and percentage, a ● while the drive reads, disc length and track count, the current
  track's artist and title, time left, and a bar for the whole disc. Under the bar are the **format chips** (FLAC or
  MP3), the **quality** dropdown of the chosen format, and the **base folder** chip (click it, or its "…", to choose a
  folder). These are locked while ripping.
- **Album header**: cover (click to choose or remove an image), album artist, album, year, genre, a **Compilation**
  box and **Disc N of M**. A label shows where the names came from: `MusicBrainz ✓` (with country, year, format and
  number of matches), `CD-Text`, `MusicBrainz: no match`, `Offline`, `MusicBrainz busy` or `Manual`. **Change…**
  reopens the release picker.
- **Table**: number, title, artist, length, state. Titles and artists can be edited.
- **Action bar**: Look up again, Eject, Stop (while ripping) and **RIP**.

### 6.2 Flow

1. **Enter Rip** with an audio CD. Playback stops. The app reads the TOC, computes the MusicBrainz Disc ID, starts the
   lookup (if enabled in Options) and reads the CD-Text in parallel.
2. **Names:**
   - one MusicBrainz match fills in the header and the table and downloads the cover;
   - several matches open the release picker, which also offers "None (type the names)";
   - no match, offline, lookup off or "None": the disc's CD-Text fills in the album artist, album, track titles,
     track artists and genre if present. Anything missing stays as "Track N" for you to type.
   - MusicBrainz data wins over CD-Text. Every field can be edited until its track's file is written.
3. **RIP** checks the names, checks that the album folder can be created and written, and checks free space (FLAC is
   estimated at about 60 % of the PCM size, MP3 from its bit rate; plus room in `%TEMP%` for the longest track).
4. Tracks are ripped in order. Each one shows `waiting`, `read 1 · N%`, `read 2 · N%`, `re-read N/3`, `encoding`, then
   `✓ reads match` or `⚠ suspect` (the tooltip says how many sectors differed or were unreadable).
5. **Stop** ends the current read, deletes the half-written file and keeps finished tracks.
6. At the end the LCD shows `RIP OK · 12/12` or `RIP · 11 OK · 1 ⚠`, the log is written, and the disc is ejected if
   "Eject CD when done" is on.

### 6.3 Folders and file names

| Case | Path |
|---|---|
| Single-artist album | `Base\<Album artist>\<Album>\<NN> - <Title>.<ext>` |
| Compilation | `Base\Various Artists\<Album>\<NN> - <Artist> - <Title>.<ext>` |
| Multi-disc release | adds `Disc <N>\` under the album folder |

- **Compilation** is ticked automatically when MusicBrainz credits the release to "Various Artists"; "feat." credits do
  not tick it. It can be changed by hand.
- Empty values become `Unknown Artist`, `Unknown Album`, `Track NN` (in the interface language).
- Names are cleaned for Windows: `\ / : * ? " < > |` and control characters become `_`, trailing spaces and dots are
  removed, reserved names (`CON`, `NUL`, `COM1`…) get a trailing `_`, and the full path is kept under 240 characters.
- Existing files: the app asks once, "Overwrite" or "Cancel". It never overwrites silently.
- Each track is written as `<name>.part.<ext>` and renamed when complete. A crash can leave `*.part.flac` or
  `*.part.mp3` files; they are incomplete and can be deleted.

### 6.4 Formats and quality

| Format | Quality | Default |
|---|---|---|
| FLAC | compression level 0–8 (all lossless; only size and speed change) | **level 4** |
| MP3 | CBR 128, 160, 192, 224, 256 or 320 kbit/s, or VBR V0–V9 (LAME) | **CBR 192 kbit/s** |

Each format remembers its own quality: switching formats brings back the quality last chosen for that format.

Tags written: title, artist, album, album artist, year, genre, track number and total, disc number and total, cover,
and the MusicBrainz release and recording IDs when known. FLAC gets Vorbis comments and a PICTURE block; MP3 gets
ID3v2.

### 6.5 Read offset

Every drive model reads audio shifted by a fixed number of samples. Set it once in Options (−3000 to +3000 samples),
using the value published for your drive in the AccurateRip drive offset list. It is saved per drive model. With the
right offset, ripped files are sample-identical to the disc.

### 6.6 Rip logs

Each rip writes a UTF-8 log to `Rip logs\<yyyy-MM-dd HHmmss> <Artist> - <Album>[ (Disc N)].log` next to the exe, or
to `%APPDATA%\MusicBurner\Rip logs` if that folder is read-only. Options shows the folder with a button to open it.
The log has the date, app version, drive and firmware, offset, C2 support, format and quality, destination, Disc ID,
where the names came from, and per track: LBA range, verdict, re-reads, differing or unreadable sectors, CRC32 of the
final audio and the files written.

## 7. Options

| Section | Settings |
|---|---|
| Appearance | Theme (dark/light), LCD color, accent color, reset colors, interface language |
| Drive | Which recorder to use when there are several |
| Burning (defaults) | Speed, pause between tracks (0 s by default; 0–10 s), initial silence (3 s by default; 0–10 s), ReplayGain (off, album or track), test write, copies (1–99), verification (on) and its mode |
| CD-Text | Block language (Spanish 0x0A by default, independent of the interface language), character set (ISO-8859-1 or ASCII only) |
| Metadata | Default state of the Extra toggle |
| Player | Intro scan length (10 s; 3–30), Across changes length on each side (5 s; 2–15) |
| Ripping | Base folder (your Music folder by default), format, FLAC level, MP3 mode and quality, read offset per drive model, automatic MusicBrainz lookup (on), rip log folder |

Burn options travel with a project: saving takes them from the current settings, and opening a project applies them
to the session (they are written to the settings file only if Options saves later).

## 8. Files the app reads and writes

| File | Where | What |
|---|---|---|
| `MusicBurner.settings.json` | Next to the exe; `%APPDATA%\MusicBurner` if that folder is read-only (Options says so) | All options |
| `*.mbproj` | Where you save it | Burn project (JSON) |
| PCM image `*.mbimg` | `%TEMP%` | Burn image (~800 MB for 80 min), reused by verification and copies, deleted afterwards |
| Rip temporary PCM | `%TEMP%` | One track at a time, deleted after encoding |
| `Rip logs\*.log` | Next to the exe, or `%APPDATA%\MusicBurner\Rip logs` | One log per rip |
| `diag-yyyyMMdd.log` | `%LOCALAPPDATA%\MusicBurner\logs` | Diagnostic log, only with `--diag` |

**Project files are treated as untrusted input**, since one may come from someone else: paths are resolved and checked
before use, device paths (`\\.\`, `\\?\`) are refused, paths to other computers prompt first (Windows would connect to
them with your credentials), and projects over 99 tracks or with out-of-range values are refused or clamped.

## 9. Troubleshooting and diagnostics

- **Run with `--diag`** to log drive events, media changes, MusicBrainz lookups, player alerts and errors to
  `%LOCALAPPDATA%\MusicBurner\logs\diag-yyyyMMdd.log`.
- **Drive plugged in while the app runs.** It is detected through Windows device notifications, with a 3-second
  fallback poll. With a disc inside, Windows itself may report the drive only after the disc spins up (about 30 s).
- **CD-Text not shown on a player.** Some players (for example, some factory car stereos) show track titles and
  performers from CD-Text but never the album; this was confirmed with several test discs and is a player limitation.
- **"No drive to play from" / "No drive to rip from"** after unplugging the drive is expected.
- **`VERIFY ERR`.** Try a lower speed or another disc.
- **MusicBrainz busy.** MusicBrainz rate-limits clients; the app retries once and then falls back to CD-Text or manual
  names.

## 10. Architecture

**Stack:** .NET 10 (LTS), Avalonia (fixed version) with CommunityToolkit.Mvvm, TagLib#, a minimal LGPL FFmpeg build
through FFmpeg.AutoGen, miniaudio for audio output, and IMAPI2 COM interop on Windows. Embedded fonts: Inter (UI),
DSEG7 Classic (LCD digits), Share Tech Mono (LCD text).

```
MusicBurner.sln
├─ src/MusicBurner.App               Avalonia views, view models, themes, resources (en/es), composition
├─ src/MusicBurner.Core              Model, Red Book rules, DiscLayout, CD-Text encoder, .mbproj, MusicBrainz
│                                    client, Disc ID, rip naming, shared IO helpers
├─ src/MusicBurner.Audio             FFmpeg decode/encode pipeline, ReplayGain (own EBU R128), dither,
│                                    PCM image, miniaudio output
├─ src/MusicBurner.Tags              Tag reading and writing with TagLib#
├─ src/MusicBurner.Optical           MMC engine: commands, queries, cue sheet, SAO writing with CD-Text,
│                                    BLANK, verification, CD player, secure ripper
├─ src/MusicBurner.Platform.Windows  IMmcTransport over IMAPI2 IDiscRecorder2Ex, drive watcher
├─ native/ffmpeg, native/miniaudio   Reproducible build scripts of the native DLLs
├─ tools/                            Hardware probes: BurnSpike, MmcCapture, QProbe
└─ tests/                            Unit tests per project, plus fixtures
```

**Platform interfaces** (`Optical`): only these touch the operating system, so the Linux port only needs a new
transport (`SG_IO`) and drive watcher (sysfs/udev).

```csharp
interface IMmcTransport : IDisposable {
    int MaxTransferBytes { get; }
    void AcquireExclusive(string appName);
    void ReleaseExclusive();
    MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout);
}
interface IDriveWatcher { IReadOnlyList<DriveId> Drives { get; } event … DrivesChanged; IMmcTransport Open(DriveId id); }
```

**Rules that keep the Linux port free of refactoring:**

1. Only `Platform.*` uses OS APIs. Analyzer `CA1416` is an error everywhere; Windows code is marked
   `[SupportedOSPlatform("windows")]`.
2. The shared projects build and pass their tests on Linux in CI.
3. No Windows assumptions in shared code (`Path.Combine`, case-sensitive names, `/` in `.mbproj` paths,
   `SpecialFolder` for settings).
4. The MMC engine is tested without hardware: a fake transport records the CDBs and answers with data captured from
   the real drive.
5. Package versions are pinned in `Directory.Packages.props` and locked with `packages.lock.json`.

**Threads.** Each IMAPI transport runs its own MTA worker thread (`DriveWorker`). Burning, erasing, verifying, playing
and ripping run off the UI thread; progress returns through `IProgress<T>` and the Avalonia dispatcher. The drive
monitor polls the inserted disc every 2 s (TEST UNIT READY + GET EVENT STATUS NOTIFICATION) and is suspended while a
burn, rip or playback owns the drive.

**Drive detection.** IMAPI2 drive events do not fire for some USB drives, so the watcher registers for Windows device
interface notifications (`CM_Register_Notification` on the CD-ROM interface class) and settles against Windows' own
device list, with a 3-second fallback poll.

## 11. How burning works

### 11.1 Audio pipeline

1. Decode with FFmpeg to PCM. MP3 encoder delay and padding are trimmed when a LAME/Xing header exists (gapless).
2. Bit-exact path: 16-bit, 44.1 kHz stereo sources without ReplayGain pass through untouched.
3. Otherwise: resample to 44 100 Hz (`libswresample`, high quality), mono to stereo / multichannel to stereo,
   optional ReplayGain (tags or own EBU R128 measurement, peak-limited), TPDF dither to 16 bits with a fixed
   per-project seed (re-burning a project gives the same audio).
4. Between tracks with no pause, resampler and dither state carry over, so no clicks at boundaries.
5. Align to sectors (2352 bytes = 588 stereo samples).

A complete temporary PCM image is built in `%TEMP%` before burning (free space is checked first). It keeps the data
flow to the drive steady and is reused for verification and copies.

### 11.2 Disc layout (Red Book)

- Track 1 pregap: 2 s (150 sectors, index 0).
- Initial silence: 3 s by default, recorded inside index 1 of track 1, because players skip index 0 and unmute late.
- Pause between tracks: 0 s by default (albums carry their own silences); global or per track, recorded as index 0.
- At most 99 tracks, at least 4 s each. The disc is always closed (SAO).

### 11.3 CD-Text

- One block; language code from Options; ISO-8859-1 or ASCII only.
- 18-byte packs (4 header, 12 text, 2 inverted CRC-16), followed by SIZE_INFO packs (0x8F). About 253 text packs
  (~3 KB) per block; use is shown live and REC is blocked over 100 %.
- Every track carries its explicit value. A value identical to the previous track's is encoded with TAB (0x09, "same
  as previous") to save space.
- GENRE is a 2-byte code from the CD-Text genre list plus the original text.
- ISRC and MCN also go into the Q subchannel through the cue sheet.
- In the lead-in, packs are sent as packed R–W subchannel, four packs per 96-byte sector, protected by their CRC only.

### 11.4 SAO write sequence

1. Exclusive access, TEST UNIT READY, READ DISC INFORMATION (disc must be blank).
2. READ ATIP for the lead-in start (a negative LBA) and the real capacity.
3. SET CD SPEED; SEND OPC INFORMATION if supported.
4. MODE SELECT page 05h: write type SAO, Test Write if requested, BUFE (underrun protection).
5. SEND CUE SHEET from the `DiscLayout`: lead-in with data form 41h when there is CD-Text, index 0 and 1 of each
   track, ISRC and MCN, lead-out.
6. WRITE(10) of the lead-in, cycling the CD-Text packs until it is full.
7. WRITE(10) of the 150-sector track 1 pregap from LBA −150.
8. WRITE(10) of the program area in 2352-byte sectors from LBA 0, in blocks under `MaxTransferBytes` (≤ 64 KB);
   READ BUFFER CAPACITY paces the writes and drives the progress.
9. SYNCHRONIZE CACHE with a long timeout while the drive writes the lead-out.
10. Release the tray and exclusive access.

Errors are decoded from the sense data (SK/ASC/ASCQ) into clear messages. Timeouts are per command.

### 11.5 Verification

0. Refresh the medium: release exclusive access, loop TEST UNIT READY and read the TOC; if it does not appear, eject
   and ask to close the tray.
1. TOC (READ TOC format 0) must match the layout.
2. CD-Text (READ TOC format 5) must match the packs sent; "not verifiable" if the drive cannot read it.
3. Audio (READ CD 0xBE, with C2 pointers if available) is compared sample by sample with the PCM image. The read
   offset is found by anchoring on the first non-silent block within ±5 sectors; all-silent tracks are checked as
   silence; edge samples the drive cannot reach because of the offset are excluded.
4. Report per track with CRC32, differing sectors, C2 errors and CD-Text state.

## 12. How playing works

- Digital reading with READ CD (CD-DA, 2352 bytes, no C2) through `CdAudioReader`, the same reader as verification and
  ripping. The drive is asked for a low read speed (about 4x) to reduce noise; full speed is restored on leaving Play.
- `PlaybackPlan` turns the TOC and the mode (normal, Intro scan, Across changes) into a list of LBA segments.
  `CdPlayer` is a state machine whose reader thread fills a ring buffer (about 3 s) that the audio callback empties.
- Output through miniaudio (shared mode, default device, follows device changes) via a small C shim, `mbaudio.dll`.
  The audio callback never blocks or allocates.
- Read offset is not corrected during playback (about 3 ms on the reference drive; inaudible).

## 13. How ripping works

- **Disc ID**: MusicBrainz's published algorithm (SHA-1 over first/last audio track, lead-out and 99 track offsets,
  Base64 with `. _ -`). On CD-Extra the data track is excluded and the lead-out is its start minus 11 400 sectors.
- **Lookup**: `GET https://musicbrainz.org/ws/2/discid/<id>?inc=artist-credits+recordings+labels&fmt=json`; if there
  is no exact match, a fuzzy `?toc=` lookup whose results are only offered in the picker. At most 1 request per
  second, `User-Agent: MusicBurner/<version>`, 10 s timeout. Only the Disc ID or TOC is sent, never personal data.
  429/503/5xx means busy: one retry after `Retry-After` (2 s by default, at most 5 s). The HTTP client follows no
  redirects on its own and keeps no cookies. Responses are untrusted: fields are trimmed and sanitized before
  becoming paths.
- **Cover**: `https://coverartarchive.org/release/<mbid>/front-500`, at most 5 HTTPS redirects; failure means no
  cover, without an error.
- **Secure read** (`SecureTrackRipper`), per track:
  - read 1 computes a checksum per block and keeps no audio; read 2 stores the audio and compares checksums;
  - differing blocks are re-read up to 3 times; as soon as two reads agree the block is resolved; otherwise the last
    read is used and the track is suspect;
  - a block with C2 errors counts as different; unreadable sectors become silence and make the track suspect;
  - the drive cache is defeated before re-reads so the data comes from the disc;
  - the read is shifted by the configured offset (AccurateRip/EAC convention); samples outside the readable area at
    the disc edges are zero-filled;
  - each file runs from its track's index 1 to the next track's index 1.
- **Encoding** with FFmpeg: its FLAC encoder, and LAME (`libmp3lame`) built statically into `avcodec`. The muxer writes
  a Xing/LAME header so MP3s are seekable. Tags are written afterwards with TagLib#.
- The rip runs at the drive's maximum speed; the drive slows down on errors by itself.

## 14. Building

### 14.1 App

Requirements: .NET 10 SDK, PowerShell 7, Windows x64.

```powershell
dotnet build MusicBurner.sln -c Release
dotnet test MusicBurner.sln -c Release
pwsh scripts/publish-win.ps1
```

`publish-win.ps1` writes `out/win-x64/MusicBurner.exe` (self-contained, single file, symbols embedded, about 50 MB)
together with `THIRD-PARTY-NOTICES.md` and `LICENSE.txt`, and a `SHA256SUMS.txt`. It restores in locked mode, refuses
to run while a copy from `out/` is running, and fails if the publish leaves extra files. No trimming and no Native AOT
(incompatible with embedded native libraries and classic COM interop).

`pwsh scripts/package-release.ps1` then writes the release files to `out/package/`:
`MusicBurner-<version>-win-x64.zip` (exe, `LICENSE.txt`, `THIRD-PARTY-NOTICES.md`), the same exe alone as
`MusicBurner-<version>-win-x64.exe`, and `SHA256SUMS.txt` for both. The version is `<Version>` in
`MusicBurner.App.csproj`.

The `Release` workflow (`.github/workflows/release.yml`) does all of this on GitHub from a clean checkout:

- Push a tag `v<Version>` (for example `v1.0.1`): build, test, package, and create a **draft** GitHub release with
  the three files and generated notes. The workflow fails if the tag does not match `<Version>`. Edit the notes and
  publish the draft by hand.
- Run it by hand (Actions > Release > Run workflow): build, test and package only. The files are a workflow artifact.

Code signing ([policy](CODE_SIGNING_POLICY.md)) runs in the same workflow, between publishing and packaging, once
the repository variable `SIGNPATH_ORGANIZATION_ID` is set. Without it the exe is built unsigned, with a warning.
The workflow uploads the exe as an artifact, SignPath signs it (artifact configuration in
[`.signpath/artifact-configuration.xml`](../.signpath/artifact-configuration.xml)), and the signed exe replaces the
unsigned one. A tag run uses the release signing policy, which waits up to 2 hours for an approval in SignPath and
must give a signature Windows trusts; a manual run uses the test signing policy.

| Setting | Kind | Value |
|---|---|---|
| `SIGNPATH_API_TOKEN` | secret | API token of a SignPath CI user that may submit to both policies |
| `SIGNPATH_ORGANIZATION_ID` | variable | SignPath organization ID; turns signing on |
| `SIGNPATH_PROJECT_SLUG` | variable | optional, default `MusicBurner` |
| `SIGNPATH_RELEASE_POLICY` / `SIGNPATH_TEST_POLICY` | variable | optional, default `release-signing` / `test-signing` |
| `SIGNPATH_ARTIFACT_CONFIGURATION_SLUG` | variable | optional, default: the project's default configuration |

### 14.2 Native libraries

The DLLs are checked in under `src/MusicBurner.Audio/runtimes/win-x64/native/`. Rebuild them only when changing
versions. Both scripts run in WSL (Ubuntu 26.04) with a mingw-w64 cross toolchain and download pinned, hash-checked
sources:

```powershell
wsl -d Ubuntu-26.04 -- bash native/ffmpeg/build-win-x64.sh
wsl -d Ubuntu-26.04 -- bash native/miniaudio/build-win-x64.sh
```

- **FFmpeg 9.0.3** (PGP-verified tarball): `avutil`, `avcodec`, `avformat`, `swresample` only. Decoders mp3, flac,
  pcm_*, wmav1/wmav2/wmapro/wmalossless; demuxers mp3, flac, wav, asf; encoders flac and libmp3lame; muxers flac and
  mp3. No `avfilter`, no programs, no network. The script fails if the configuration enables anything GPL or nonfree.
  The FFmpeg major must follow the FFmpeg.AutoGen major.
- **LAME 3.100**, static inside `avcodec-63.dll`.
- **miniaudio 0.11.26**, wrapped by `native/miniaudio/mbaudio.c` into `mbaudio.dll`.

Exact versions, hashes and toolchain packages are in each folder's `README.md` and `BUILDINFO-win-x64.txt`.

### 14.3 Tools

| Tool | Purpose |
|---|---|
| `tools/BurnSpike` | Hardware spike that burns a real album plan (layout, CD-Text, media) end to end. |
| `tools/MmcCapture` | Records real drive responses as JSON fixtures for the fake transport used in tests. |
| `tools/QProbe` | Read-only probes: whether a closed CD-R's program area was really written, and read benchmarks (GET PERFORMANCE, SET STREAMING, READ CD MSF). |

## 15. Testing

```powershell
dotnet test MusicBurner.sln -c Release
wsl -d Ubuntu-26.04 -- bash scripts/test-linux.sh   # shared projects on Linux
```

About 1,300 tests across Core, Optical, Audio, Tags, App, Platform.Windows and QProbe. The MMC engine, verification,
player and ripper are tested against a fake transport with captured drive data; the encoder round-trips synthetic PCM;
the MusicBrainz client runs against a fake HTTP handler (matches, busy, timeouts, malicious names).

**CI** (`.github/workflows/ci.yml`) runs on every push and pull request: a Windows job builds the solution and runs all
tests; a Linux job runs the shared projects through `scripts/test-linux.sh`. Actions are pinned to commit SHAs and
NuGet restores in locked mode. Dependabot proposes updates.

**Hardware tests** need a person present to change discs. Covered so far on the GU90N: burns with verification and
CD-Text, simulation, playback of burned and pressed discs, a full FLAC rip (7/7 tracks matching), and hot-plugging the
drive with and without a disc. Still pending: MP3 rips (VBR V0, CBR 320), stopping a rip mid-track, checking FLAC
CRCs against the rip log, read offset confirmation, a clean-machine run of the exe, and a car-stereo test of a ripped
disc.

## 16. Hardware findings

Reference drive: HL-DT-ST DVD+-RW GU90N (firmware A1C1/A1C2), USB.

- Feature 002Eh = `0x6F` (BUF, SAO, Raw, Test Write, CD-RW, R-W). Write speeds 24x, 16x, 10x. An 80-minute CD-R reports
  359 843 sectors through IMAPI (79:57); the real DAO capacity comes from the ATIP.
- **Simulation**: the drive honors Test Write in SAO, but afterwards reports a closed disc with a phantom TOC until the
  disc is ejected and reinserted. The app does not judge a simulation until it sees the disc reloaded.
- **After a real burn** the drive or Windows may eject the disc; verification asks to reinsert it.
- **First real burn** (8 tracks, 10x, SAO + CD-Text): verified bit for bit, CD-Text OK, read offset −132 samples.
- **Exclusive access**: with a blank CD-R, Explorer holds the volume; the app first asks politely, then forces if
  nobody owns it.
- **READ TOC format 5** (CD-Text) takes about 8 s on this drive.
- **Car stereo** (2018 Renault Sandero factory radio): plays fine and shows CD-Text track titles and performers at
  once, but never the album name (shown as "No name"/"Root"), with several encodings tried. A player limitation.
- **Hot-plug**: IMAPI2 drive events never fire for this USB drive; detection uses Windows device notifications. With a
  disc inside, Windows reports the drive about 30 s after it is plugged in.

## 17. Licenses

MusicBurner is licensed under the **GNU General Public License, version 3 or later** ([LICENSE](../LICENSE)). It
embeds:

| Component | License |
|---|---|
| FFmpeg 9.0.3 (minimal build) | LGPL-2.1-or-later |
| LAME 3.100 (inside avcodec) | LGPL-2.0-or-later |
| TagLib# 2.3.0 | LGPL-2.1-only |
| miniaudio 0.11.26 | Public domain (Unlicense) or MIT-0 |
| Avalonia, CommunityToolkit.Mvvm, FFmpeg.AutoGen, SkiaSharp, HarfBuzzSharp, .NET runtime and others | MIT |
| ANGLE | BSD-3-Clause |
| Inter, DSEG7 Classic, Share Tech Mono | SIL OFL 1.1 |

Full texts, versions and source links are in [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md), which ships next to
the exe. MusicBrainz data is CC0; cover images keep their owners' rights and are used for the user's personal copy.

## 18. Roadmap

- **Linux port** with the same interface: an `SG_IO` transport, a sysfs/udev drive watcher, and linux-x64 builds of
  FFmpeg and miniaudio. The design is ready and the shared code already runs on Linux.
- **AccurateRip** verification of rips (not planned yet).
- **Submitting Disc IDs to MusicBrainz** (not designed yet; burned discs must not be submitted, since their TOC differs
  from the pressed disc).
