#!/usr/bin/env bash
# Regenerates the audio fixtures of MusicBurner.Audio.Tests (task 9, spec §8).
# Requires: ffmpeg and lame (Debian/Ubuntu: sudo apt install ffmpeg lame).
# Run from anywhere: the files are written next to this script.
#
# Signals: 2 s of a 1 kHz sine (-6 dBFS) plus low-level noise. aevalsrc's random() is
# deterministic, so re-running the script produces the same PCM. The two
# sine96k_part*.flac files are one continuous 4 s pure sine at 96 kHz cut exactly in half.
set -euo pipefail
cd "$(dirname "$0")"

FF=(ffmpeg -hide_banner -loglevel error -y)
BITEXACT=(-fflags +bitexact -flags:a +bitexact -map_metadata -1)
SIG='0.5*sin(2*PI*1000*t)+0.05*(2*random(0)-1)|0.5*sin(2*PI*1000*t+1)+0.05*(2*random(1)-1)'
MONO='0.5*sin(2*PI*1000*t)+0.05*(2*random(0)-1)'

# Reference PCM: 16-bit 44.1 kHz stereo, exactly 88200 frames.
"${FF[@]}" -f lavfi -i "aevalsrc=${SIG}:s=44100:d=2" -c:a pcm_s16le "${BITEXACT[@]}" sine_noise_44k16.wav

# MP3 with LAME/Xing header (encoder delay and padding recorded): gapless.
lame --quiet --noreplaygain -b 192 sine_noise_44k16.wav mp3_lame.mp3

# MP3 without the LAME/Xing header (-t): no gapless information.
lame --quiet --noreplaygain -t -b 192 sine_noise_44k16.wav mp3_nolame.mp3

# FLAC 16-bit 44.1 kHz (lossless copy of the reference PCM).
"${FF[@]}" -i sine_noise_44k16.wav -c:a flac -sample_fmt s16 "${BITEXACT[@]}" flac16_44k.flac

# FLAC 24-bit 96 kHz.
"${FF[@]}" -f lavfi -i "aevalsrc=${SIG}:s=96000:d=2" -c:a flac -sample_fmt s32 -bits_per_raw_sample 24 \
  "${BITEXACT[@]}" flac24_96k.flac

# WAV 16-bit 44.1 kHz mono.
"${FF[@]}" -f lavfi -i "aevalsrc=${MONO}:s=44100:d=2" -c:a pcm_s16le "${BITEXACT[@]}" wav16_44k_mono.wav

# WMA (wmav2).
"${FF[@]}" -i sine_noise_44k16.wav -c:a wmav2 -b:a 128k "${BITEXACT[@]}" wma.wma

# Continuous 1 kHz sine at 24-bit 96 kHz, cut at sample 192000 into two contiguous tracks.
CONT='0.5*sin(2*PI*1000*t)|0.5*sin(2*PI*1000*t)'
"${FF[@]}" -f lavfi -i "aevalsrc=${CONT}:s=96000:d=4" -af "atrim=end_sample=192000" \
  -c:a flac -sample_fmt s32 -bits_per_raw_sample 24 "${BITEXACT[@]}" sine96k_part1.flac
"${FF[@]}" -f lavfi -i "aevalsrc=${CONT}:s=96000:d=4" -af "atrim=start_sample=192000,asetpts=PTS-STARTPTS" \
  -c:a flac -sample_fmt s32 -bits_per_raw_sample 24 "${BITEXACT[@]}" sine96k_part2.flac

# The DRM-protected WMA case uses a synthetic ASF header built in the tests (PipelineTests),
# since real DRM content cannot be produced.

ls -l ./*.wav ./*.mp3 ./*.flac ./*.wma
