# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by
[SignPath Foundation](https://signpath.org/).

> Status: not signed yet. The project is applying to the SignPath Foundation; until it is accepted, releases are not
> signed and Windows SmartScreen warns on the first run.

## What is signed

Only `MusicBurner.exe` from the official releases on
[GitHub](https://github.com/PunkCG2/MusicBurner/releases). It is built from this repository by the `Release` workflow
([`.github/workflows/release.yml`](../.github/workflows/release.yml)) on GitHub Actions, from the commit of the
release tag, and signed through SignPath before it is packaged. Builds made anywhere else, including local builds and
forks, are not signed.

The exe embeds third-party open-source components (the .NET runtime, Avalonia, FFmpeg, LAME, TagLib# and others; see
[THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md)), built from source or taken from their official packages. Each
release is signed only after the maintainer approves its signing request in SignPath.

## Team roles

| Role | Members |
|---|---|
| Committers and reviewers | [PunkCG2](https://github.com/PunkCG2) |
| Approvers | [PunkCG2](https://github.com/PunkCG2) |

All members must use multi-factor authentication on GitHub and SignPath.

## Privacy

MusicBurner sends no telemetry and makes network requests only in the Rip mode, to name a disc:

- [MusicBrainz](https://musicbrainz.org/): the disc's Disc ID and table of contents, to look up the album.
- [Cover Art Archive](https://coverartarchive.org/): the release ID found on MusicBrainz, to download the cover.

Burning and playing never use the network. See the privacy policies of those services for what they record.
