# GU90N MMC fixtures

Real responses of the reference drive (HL-DT-ST DVD+-RW GU90N, USB, firmware A1C1),
captured with `tools/MmcCapture`. `FakeTransport` (Optical tests) replays them by CDB.

Each `<set>/<command>.json` is:

```json
{ "cdb": "hex", "dataIn": "hex", "sense": "hex" }
```

- `dataIn`: only the bytes the drive transferred (may be shorter than the CDB allocation length).
- `sense`: empty when the command succeeded. Otherwise an 18-byte **fixed-format** (70h) sense
  buffer rebuilt from SK/ASC/ASCQ (the transport exposes only those three fields).

| File | CDB |
|---|---|
| `test-unit-ready` | `000000000000` |
| `inquiry` | `120000002400` |
| `get-configuration` | `46000000000000800000` (RT=0, all features, alloc 0x8000) |
| `read-disc-information` | `51000000000000080000` |
| `read-toc-format0` | `43000000000000080000` |
| `read-atip-format4` | `43020400000000080000` (MSF=1) |
| `read-toc-format5` | `43000500000000800000` (CD-Text) |
| `get-performance-type03` | `AC0000000000000000200300` (write speed descriptors) |
| `mode-sense-page05` | `5A000500000000010000` |
| `mode-sense-page2a` | `5A002A00000000010000` |
| `get-event-status-media` | `4A010000100000000800` (polled, media class) |

## Sets

| Set | Medium | Status |
|---|---|---|
| `blank-cdr/` | Blank CD-R (profile 0009h) | Captured 2026-12-04. MaxTransferBytes = 65536. |
| `used-cdrw/` | CD-RW with data (profile 000Ah) | **Pending**: needs a disc swap. |
| `empty/` | Empty tray | **Pending**: needs the tray emptied. |

All commands are read-only; the tool sends no WRITE, BLANK, MODE SELECT or exclusive-access command.

## Capturing the pending sets

Run from the repository root, in a normal (non-elevated) console, with the drive at `F:`.

1. Insert a CD-RW that holds data, wait until the drive stops spinning up, then run:

   ```
   dotnet run --project tools/MmcCapture -- --drive F: --out tests/fixtures/gu90n/used-cdrw
   ```

2. Eject the disc and leave the tray empty (closed), then run:

   ```
   dotnet run --project tools/MmcCapture -- --drive F: --out tests/fixtures/gu90n/empty
   ```

The tool prints one line per command (`OK` or `CHECK SK/ASC/ASCQ`). A `CHECK` is a valid capture
(for example `02/3A/xx` on the empty tray); only `EXCEPTION` lines mean the capture failed.
