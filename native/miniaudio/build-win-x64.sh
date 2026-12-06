#!/usr/bin/env bash
# mbaudio.dll: thin playback shim over miniaudio (spec §6.4), cross-compiled with MinGW-w64.
#
# Usage (from the repository root, on Windows):
#   wsl -d Ubuntu-26.04 -- bash native/miniaudio/build-win-x64.sh
#
# Requirements inside the Linux environment:
#   x86_64-w64-mingw32-gcc (win32 thread model), curl, tar, sha256sum.
#
# Outputs:
#   native/miniaudio/out/win-x64/mbaudio.dll                  (build output, git-ignored)
#   src/MusicBurner.Audio/runtimes/win-x64/native/mbaudio.dll (committed copy)
#   native/miniaudio/BUILDINFO-win-x64.txt                    (committed: version, hashes, toolchain, exports, imports)
#
# The script is written so that a linux-x64 variant only needs a different
# target block (see the "Target block" section below).
set -euo pipefail

# ---- Pinned source --------------------------------------------------------------
# Latest 0.11.x release of https://github.com/mackron/miniaudio on 2026-12-06.
MINIAUDIO_VERSION="0.11.26"
MINIAUDIO_TARBALL="miniaudio-${MINIAUDIO_VERSION}.tar.gz"
MINIAUDIO_URL="https://github.com/mackron/miniaudio/archive/refs/tags/${MINIAUDIO_VERSION}.tar.gz"
MINIAUDIO_SHA256="838ba55a21c9142adf7b76bdc4351e5cd8b7ae128f46b25ec25f94ae9969c600"

# ---- Paths ----------------------------------------------------------------------
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
OUT_DIR="${SCRIPT_DIR}/out/win-x64"
RUNTIME_DIR="${REPO_ROOT}/src/MusicBurner.Audio/runtimes/win-x64/native"
# Work in a Linux-local directory: /mnt/<drive> is much slower.
WORK_DIR="${MB_MINIAUDIO_WORK:-${HOME}/mb-miniaudio-build}"
SRC_DIR="${WORK_DIR}/miniaudio-${MINIAUDIO_VERSION}"
BUILD_DIR="${WORK_DIR}/build-win-x64"

CROSS=x86_64-w64-mingw32-

for tool in "${CROSS}gcc" "${CROSS}objdump" "${CROSS}strip" curl tar sha256sum; do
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
if [ ! -f "$MINIAUDIO_TARBALL" ]; then
    curl -fsSLo "$MINIAUDIO_TARBALL.part" "$MINIAUDIO_URL"
    mv "$MINIAUDIO_TARBALL.part" "$MINIAUDIO_TARBALL"
fi
ACTUAL_SHA256="$(sha256sum "$MINIAUDIO_TARBALL" | cut -d' ' -f1)"
if [ "$MINIAUDIO_SHA256" != "$ACTUAL_SHA256" ]; then
    # Deleted, so the next run downloads it again.
    rm -f "$MINIAUDIO_TARBALL"
    echo "error: SHA256 mismatch for $MINIAUDIO_TARBALL: expected $MINIAUDIO_SHA256, got $ACTUAL_SHA256" >&2
    exit 1
fi
echo "SHA256 OK ($ACTUAL_SHA256)"

rm -rf "$SRC_DIR" "$BUILD_DIR"
tar -xzf "$MINIAUDIO_TARBALL"

HEADER_VERSION="$(awk '/#define MA_VERSION_(MAJOR|MINOR|REVISION)/ {v = v (v ? "." : "") $3} END {print v}' "$SRC_DIR/miniaudio.h")"
[ "$HEADER_VERSION" = "$MINIAUDIO_VERSION" ] \
    || { echo "error: miniaudio.h reports $HEADER_VERSION, expected $MINIAUDIO_VERSION" >&2; exit 1; }

# ---- Build ----------------------------------------------------------------------
# Reproducibility: binutils stamps PE headers with the current time unless
# SOURCE_DATE_EPOCH is set. Fixed to the publication time of the 0.11.26 release
# (2026-10-31T03:43:51Z), so two clean builds give byte-identical DLLs.
export SOURCE_DATE_EPOCH=1793418231
export TZ=UTC LC_ALL=C

mkdir -p "$BUILD_DIR"
cp "$SCRIPT_DIR/mbaudio.c" "$SRC_DIR/miniaudio.h" "$BUILD_DIR"/
cd "$BUILD_DIR"

# Target block (win-x64). A linux-x64 script would replace only this command
# (gcc -O2 -shared -fPIC ... -o libmbaudio.so) and the output name.
COMPILE=(${CROSS}gcc -O2 -shared -static-libgcc -Wl,--no-insert-timestamp
         -DMA_NO_DECODING -DMA_NO_ENCODING -DMA_NO_GENERATION -o mbaudio.dll mbaudio.c)
echo "${COMPILE[*]}"
"${COMPILE[@]}"
${CROSS}strip --strip-unneeded mbaudio.dll

# ---- Inspect --------------------------------------------------------------------
EXPECTED_STAMP="$(date -u -d "@${SOURCE_DATE_EPOCH}" '+%a %b %e %H:%M:%S %Y')"
STAMP="$(${CROSS}objdump -p mbaudio.dll | awk -F'\t+' '/^Time\/Date\t/ && !n++ {print $2}')"
case "$STAMP" in
    "$EXPECTED_STAMP"|"Thu Jan  1 00:00:00 1970") ;;
    *) echo "error: mbaudio.dll PE timestamp '$STAMP' is not fixed ('$EXPECTED_STAMP')" >&2; exit 1 ;;
esac

# Exported names, from the "[Ordinal/Name Pointer] Table" of objdump -p.
EXPORTS="$(${CROSS}objdump -p mbaudio.dll \
    | awk '/\[Ordinal\/Name Pointer\] Table/ {t = 1; next} t && /^[ \t]*$/ {t = 0} t && /\+base\[/ {print $NF}' | sort)"
EXPECTED_EXPORTS="$(printf '%s\n' mbp_close mbp_open mbp_start mbp_stop mbp_version | sort)"
if [ "$EXPORTS" != "$EXPECTED_EXPORTS" ]; then
    echo "error: unexpected exports:" >&2
    echo "$EXPORTS" >&2
    exit 1
fi

ALLOWED_IMPORTS='^(KERNEL32|msvcrt|api-ms-win-[a-z0-9-]+)\.dll$'
IMPORTS="$(${CROSS}objdump -p mbaudio.dll | awk '/DLL Name:/ {print $3}')"
BAD=0
while read -r dep; do
    if ! [[ "${dep,,}" =~ ${ALLOWED_IMPORTS,,} ]]; then
        echo "error: mbaudio.dll imports non-system DLL $dep" >&2
        BAD=1
    fi
done <<< "$IMPORTS"
[ "$BAD" -eq 0 ] || exit 1

mkdir -p "$OUT_DIR" "$RUNTIME_DIR"
cp mbaudio.dll "$OUT_DIR"/

{
    echo "miniaudio ${MINIAUDIO_VERSION}"
    echo "source: ${MINIAUDIO_URL}"
    echo "sha256: ${ACTUAL_SHA256}"
    echo "miniaudio.h sha256: $(sha256sum "$SRC_DIR/miniaudio.h" | cut -d' ' -f1)"
    # LF-normalized, so a CRLF checkout (core.autocrlf) records the same hash as the repository blob.
    echo "mbaudio.c sha256 (LF): $(tr -d '\r' < "$SCRIPT_DIR/mbaudio.c" | sha256sum | cut -d' ' -f1)"
    echo "SOURCE_DATE_EPOCH: ${SOURCE_DATE_EPOCH}"
    echo "compiler: $(${CROSS}gcc --version | awk 'NR==1')"
    echo "packages:"
    dpkg-query -W gcc-mingw-w64-x86-64-win32 mingw-w64-x86-64-dev binutils-mingw-w64-x86-64 2>/dev/null \
        | sed 's/^/    /' || echo "    (dpkg-query unavailable)"
    echo "command: ${COMPILE[*]}"
    echo "post: ${CROSS}strip --strip-unneeded mbaudio.dll"
    echo
    echo "mbaudio.dll $(stat -c %s mbaudio.dll) bytes sha256=$(sha256sum mbaudio.dll | cut -d' ' -f1)"
    echo "$EXPORTS" | sed 's/^/    exports /'
    echo "$IMPORTS" | sed 's/^/    imports /'
} > "$OUT_DIR/BUILDINFO.txt"
cat "$OUT_DIR/BUILDINFO.txt"
cp "$OUT_DIR/BUILDINFO.txt" "$SCRIPT_DIR/BUILDINFO-win-x64.txt"

cp "$OUT_DIR/mbaudio.dll" "$RUNTIME_DIR"/
echo "mbaudio.dll copied to $RUNTIME_DIR"
