#!/usr/bin/env bash
# Minimal LGPL FFmpeg build for MusicBurner (win-x64), cross-compiled with MinGW-w64.
#
# Usage (from the repository root, on Windows):
#   wsl -d Ubuntu-26.04 -- bash native/ffmpeg/build-win-x64.sh
#
# Requirements inside the Linux environment:
#   x86_64-w64-mingw32-gcc (win32 thread model), nasm, make, curl, gpg, sha256sum.
#
# Outputs:
#   native/ffmpeg/out/win-x64/*.dll          (build output, git-ignored)
#   src/MusicBurner.Audio/runtimes/win-x64/native/*.dll   (committed copy)
#   native/ffmpeg/BUILDINFO-win-x64.txt      (committed: version, hashes, toolchain, imports)
#
# The script is written so that a linux-x64 variant only needs a different
# cross/target block (see TARGET_FLAGS below).
set -euo pipefail

# ---- Pinned source --------------------------------------------------------------
# FFmpeg major must match FFmpeg.AutoGen (Directory.Packages.props: 9.0.1.1 ->
# FFmpeg 9.0.x, avcodec-63 / avformat-63 / avutil-61 / swresample-7).
FFMPEG_VERSION="9.0.3"
FFMPEG_TARBALL="ffmpeg-${FFMPEG_VERSION}.tar.xz"
FFMPEG_URL="https://ffmpeg.org/releases/${FFMPEG_TARBALL}"
FFMPEG_SHA256="ca9648b3add91f598ae8fecdddc18d8e58adc210efff22fd14a3ed39664aa7da"
# FFmpeg release signing key (ffmpeg-devel@ffmpeg.org), as published on
# https://ffmpeg.org/download.html
FFMPEG_KEY_FPR="FCF986EA15E6E293A5644F10B4322F04D67658D8"

# ---- Paths ----------------------------------------------------------------------
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
OUT_DIR="${SCRIPT_DIR}/out/win-x64"
RUNTIME_DIR="${REPO_ROOT}/src/MusicBurner.Audio/runtimes/win-x64/native"
# Build in a Linux-local directory: building on /mnt/<drive> is much slower.
WORK_DIR="${MB_FFMPEG_WORK:-${HOME}/mb-ffmpeg-build}"
SRC_DIR="${WORK_DIR}/ffmpeg-${FFMPEG_VERSION}"
BUILD_DIR="${WORK_DIR}/build-win-x64"
# Neutral prefix: it is embedded in the DLLs (avutil_configuration); files go to DESTDIR.
PREFIX="/ffmpeg"
DESTDIR="${WORK_DIR}/install-win-x64"

CROSS=x86_64-w64-mingw32-
JOBS="$(nproc)"

for tool in "${CROSS}gcc" "${CROSS}objdump" "${CROSS}strip" nasm make curl gpg sha256sum; do
    command -v "$tool" >/dev/null || { echo "missing tool: $tool" >&2; exit 1; }
done

# Only the win32 thread model avoids a libwinpthread-1.dll dependency.
if ${CROSS}gcc -v 2>&1 | grep 'Thread model: posix' >/dev/null; then
    echo "error: ${CROSS}gcc uses the posix thread model; select the win32 variant" \
         "(update-alternatives --set ${CROSS}gcc /usr/bin/${CROSS}gcc-win32)" >&2
    exit 1
fi

mkdir -p "$WORK_DIR"
cd "$WORK_DIR"

# ---- Fetch and verify -----------------------------------------------------------
# Download to *.part and rename, so an interrupted download is never reused.
fetch() {
    [ -f "$2" ] && return 0
    curl -fsSLo "$2.part" "$1"
    mv "$2.part" "$2"
}
# A tarball that fails verification is deleted, so the next run downloads it again.
reject() {
    echo "error: $1" >&2
    rm -f "$FFMPEG_TARBALL" "$FFMPEG_TARBALL.asc"
    exit 1
}
fetch "$FFMPEG_URL"     "$FFMPEG_TARBALL"
fetch "$FFMPEG_URL.asc" "$FFMPEG_TARBALL.asc"

export GNUPGHOME="${WORK_DIR}/gnupg"
mkdir -p "$GNUPGHOME"; chmod 700 "$GNUPGHOME"
if ! gpg --batch --list-keys "$FFMPEG_KEY_FPR" >/dev/null 2>&1; then
    fetch https://ffmpeg.org/ffmpeg-devel.asc "${WORK_DIR}/ffmpeg-devel.asc"
    gpg --batch --import "${WORK_DIR}/ffmpeg-devel.asc"
fi
GPG_STATUS="$(gpg --batch --status-fd 1 --verify "$FFMPEG_TARBALL.asc" "$FFMPEG_TARBALL" 2>/dev/null || true)"
case "$GPG_STATUS" in
    *"VALIDSIG ${FFMPEG_KEY_FPR}"*) echo "PGP signature OK ($FFMPEG_KEY_FPR)" ;;
    *) reject "PGP signature of $FFMPEG_TARBALL is not valid for $FFMPEG_KEY_FPR" ;;
esac

ACTUAL_SHA256="$(sha256sum "$FFMPEG_TARBALL" | cut -d' ' -f1)"
[ "$FFMPEG_SHA256" = "$ACTUAL_SHA256" ] \
    || reject "SHA256 mismatch for $FFMPEG_TARBALL: expected $FFMPEG_SHA256, got $ACTUAL_SHA256"
echo "SHA256 OK ($ACTUAL_SHA256)"

rm -rf "$SRC_DIR" "$BUILD_DIR" "$DESTDIR"
tar -xf "$FFMPEG_TARBALL"

# ---- Configure ------------------------------------------------------------------
# Component selection: verbatim from the task brief (spec §5).
COMPONENT_FLAGS=(
    --disable-everything --disable-gpl --disable-nonfree --disable-programs
    --disable-avfilter --disable-network --enable-shared
    --enable-decoder=mp3float,mp3,flac,pcm_s16le,pcm_s24le,pcm_s32le,pcm_f32le,wmav1,wmav2,wmapro,wmalossless
    # Extra WAV variants (controller ruling: spec §5 says pcm_*).
    --enable-decoder=pcm_u8,pcm_s16be,pcm_s24be,pcm_f64le,pcm_alaw,pcm_mulaw
    --enable-demuxer=mp3,flac,wav,asf
    --enable-parser=mpegaudio,flac
    --enable-protocol=file
    --enable-swresample
)
# Libraries not listed in spec §5 and build hygiene.
EXTRA_FLAGS=(
    --disable-avdevice --disable-swscale
    --disable-static --disable-doc --disable-debug
    --disable-autodetect --enable-w32threads
    --pkg-config=false
)
# Target block (win-x64). A linux-x64 script would replace only this block.
TARGET_FLAGS=(
    --enable-cross-compile --cross-prefix="${CROSS}"
    --arch=x86_64 --target-os=mingw32
    --extra-ldflags="-static-libgcc -Wl,--no-insert-timestamp"
)

# Reproducibility: binutils (ld, strip/objcopy) stamp PE headers with the current time
# unless SOURCE_DATE_EPOCH is set. Fixed to the signature time of the 9.0.3 release
# (2026-11-28), so two clean builds give byte-identical DLLs.
export SOURCE_DATE_EPOCH=1795843130
export TZ=UTC LC_ALL=C

mkdir -p "$BUILD_DIR"
cd "$BUILD_DIR"
"$SRC_DIR/configure" --prefix="$PREFIX" \
    "${COMPONENT_FLAGS[@]}" "${EXTRA_FLAGS[@]}" "${TARGET_FLAGS[@]}"

LICENSE_LINE="$(grep '#define FFMPEG_LICENSE' config.h)"
echo "$LICENSE_LINE"
case "$LICENSE_LINE" in
    *'"LGPL version 2.1 or later"') ;;
    *) echo "error: build is not LGPL-2.1+: $LICENSE_LINE" >&2; exit 1 ;;
esac
if grep -Eq '^#define CONFIG_(GPL|NONFREE|GPLV3) 1' config.h; then
    echo "error: GPL/nonfree/GPLv3 enabled in config.h" >&2; exit 1
fi

# ---- Build ----------------------------------------------------------------------
make -j"$JOBS"
make install DESTDIR="$DESTDIR"

# ---- Collect, strip, inspect ----------------------------------------------------
mkdir -p "$OUT_DIR" "$RUNTIME_DIR"
rm -f "$OUT_DIR"/*.dll
cp "$DESTDIR$PREFIX"/bin/*.dll "$OUT_DIR"/
${CROSS}strip --strip-unneeded "$OUT_DIR"/*.dll

EXPECTED_STAMP="$(date -u -d "@${SOURCE_DATE_EPOCH}" '+%a %b %e %H:%M:%S %Y')"
for dll in "$OUT_DIR"/*.dll; do
    STAMP="$(${CROSS}objdump -p "$dll" | awk -F'\t+' '/^Time\/Date\t/ && !n++ {print $2}')"
    case "$STAMP" in
        "$EXPECTED_STAMP"|"Thu Jan  1 00:00:00 1970") ;;
        *) echo "error: $(basename "$dll") PE timestamp '$STAMP' is not fixed ('$EXPECTED_STAMP')" >&2; exit 1 ;;
    esac
done

ALLOWED_IMPORTS='^(KERNEL32|msvcrt|bcrypt|api-ms-win-[a-z0-9-]+|avutil-[0-9]+|avcodec-[0-9]+|avformat-[0-9]+|swresample-[0-9]+)\.dll$'
{
    echo "FFmpeg ${FFMPEG_VERSION}"
    echo "source: ${FFMPEG_URL}"
    echo "sha256: ${ACTUAL_SHA256}"
    echo "pgp: VALIDSIG ${FFMPEG_KEY_FPR}"
    echo "SOURCE_DATE_EPOCH: ${SOURCE_DATE_EPOCH}"
    echo "compiler: $(${CROSS}gcc --version | awk 'NR==1')"
    echo "packages:"
    dpkg-query -W gcc-mingw-w64-x86-64-win32 mingw-w64-x86-64-dev binutils-mingw-w64-x86-64 nasm 2>/dev/null \
        | sed 's/^/    /' || echo "    (dpkg-query unavailable)"
    echo "${LICENSE_LINE}"
    echo "configure: $(grep '#define FFMPEG_CONFIGURATION' config.h | sed 's/^#define FFMPEG_CONFIGURATION //')"
    echo
    for dll in "$OUT_DIR"/*.dll; do
        echo "$(basename "$dll") $(stat -c %s "$dll") bytes sha256=$(sha256sum "$dll" | cut -d' ' -f1)"
        ${CROSS}objdump -p "$dll" | awk '/DLL Name:/ {print "    imports " $3}'
    done
} > "$OUT_DIR/BUILDINFO.txt"
cat "$OUT_DIR/BUILDINFO.txt"
cp "$OUT_DIR/BUILDINFO.txt" "$SCRIPT_DIR/BUILDINFO-win-x64.txt"

BAD=0
for dll in "$OUT_DIR"/*.dll; do
    while read -r dep; do
        if ! [[ "${dep,,}" =~ ${ALLOWED_IMPORTS,,} ]]; then
            echo "error: $(basename "$dll") imports non-system DLL $dep" >&2
            BAD=1
        fi
    done < <(${CROSS}objdump -p "$dll" | awk '/DLL Name:/ {print $3}')
done
[ "$BAD" -eq 0 ] || exit 1

rm -f "$RUNTIME_DIR"/*.dll
cp "$OUT_DIR"/*.dll "$RUNTIME_DIR"/
echo "DLLs copied to $RUNTIME_DIR"
