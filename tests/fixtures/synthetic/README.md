# Synthetic MMC fixtures

Hand-built responses in the same JSON format as `../gu90n` (see its README), shaped per MMC-6 to reproduce media
states seen on real hardware that were not captured.

## Sets

- `closed-audio-0008`: a closed audio CD-R that the drive reports with the CD-ROM profile 0008h (as the GU90N does
  for a finalized CD-R). Disc status complete (0Eh: complete disc, complete session), lead-in/lead-out fields FFh,
  no readable ATIP (05/24/00), and a READ TOC format 0 with three audio tracks (control 0) and the lead-out at
  LBA 141 975 (31:33).
