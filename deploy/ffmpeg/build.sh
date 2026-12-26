#!/usr/bin/bash
# Builds the small FFmpeg of PhotoLibrary (task 4.8): reads videos from MP4, MOV and 3GP and saves one picture. LGPL parts only,
# no other libraries. deploy/windows/build-ffmpeg.ps1 runs this inside its own MSYS2 (UCRT64: gcc, nasm, make, diffutils).
# This file also goes into the installer next to FFmpeg's source: it is part of "how the program was built".
#
#   build.sh <version>     needs ffmpeg-<version>.tar.xz in the current folder; leaves the result in ./out
set -euo pipefail

version="$1"
here="$PWD"

# A fixed date instead of "now" (2026-01-01), so that every build of the same source is byte for byte the same.
export SOURCE_DATE_EPOCH=1767225600
export LC_ALL=C TZ=UTC

options=(
  # Nothing by default, and never pick up a library that happens to be on this computer.
  --disable-everything --disable-autodetect --disable-network --disable-doc --disable-debug
  --disable-ffplay --disable-ffprobe --disable-avdevice
  --disable-pthreads --enable-w32threads
  # Read a file: MP4, MOV and 3GP are one reader in FFmpeg.
  --enable-protocol=file --enable-demuxer=mov
  # The video formats, all FFmpeg's own code (mpeg4 and h263 are for the 3GP files of old phones). Not AV1: it needs a library.
  --enable-decoder=h264,hevc,vp9,prores,mpeg4,h263,mjpeg
  --enable-parser=h264,hevc,vp9,mpeg4video,h263
  # Save one picture. BMP, because FFmpeg's PNG writer needs the zlib library.
  --enable-encoder=bmp --enable-muxer=image2
  # Turn the picture upright and change its colours to what BMP needs.
  --enable-filter=scale,format,null,transpose,hflip,vflip,rotate,trim
  # One file that needs only Windows itself, without a time stamp.
  --extra-ldflags='-static -Wl,--no-insert-timestamp'
)

rm -rf "ffmpeg-$version" out
mkdir out
tar xf "ffmpeg-$version.tar.xz"
cd "ffmpeg-$version"

echo "Configuring (2 to 3 minutes)..."
./configure "${options[@]}" > "$here/out/configure.log" 2>&1 || { tail -n 20 "$here/out/configure.log"; exit 1; }
echo "Compiling..."
make -j"$(nproc)" ffmpeg.exe > "$here/out/make.log" 2>&1 || { tail -n 20 "$here/out/make.log"; exit 1; }

cp ffmpeg.exe "$here/out/"

# The DLLs the program needs. build-ffmpeg.ps1 checks that all of them belong to Windows.
objdump -p ffmpeg.exe | sed -n 's/^[[:space:]]*DLL Name: //p' > "$here/out/dlls.txt"

# Licence texts: FFmpeg's own, and those of the small compiler parts inside the program (found with the linker's map: mingw-w64's
# runtime, its thread helper winpthreads, and libgcc).
mkdir "$here/out/licenses"
cp LICENSE.md COPYING.LGPLv2.1 "$here/out/licenses/"
cp /ucrt64/share/licenses/crt/COPYING.MinGW-w64-runtime.txt "$here/out/licenses/mingw-w64-runtime.txt"
cp /ucrt64/share/licenses/winpthreads/COPYING "$here/out/licenses/mingw-w64-winpthreads.txt"
cp /ucrt64/share/licenses/gcc/COPYING.RUNTIME "$here/out/licenses/gcc-runtime-exception.txt"
cp /ucrt64/share/licenses/gcc/COPYING3 "$here/out/licenses/gcc-GPLv3.txt"
