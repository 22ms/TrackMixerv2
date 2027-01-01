#!/usr/bin/env bash
# Builds the ffmpeg.exe that ships with Track Mixer, reduced to what the export needs.
# Runs on Debian or Ubuntu with: curl gcc git libc6-dev make meson nasm ninja-build pkg-config xz-utils
# Usage: build-ffmpeg.sh <output folder> [x64 x86 arm64]
set -euo pipefail

FFMPEG=9.1
FFMPEG_SHA256=1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433
X264_COMMIT=b35605ace3ddf7c1a5d67a2eb553f034aef41d55
DAV1D_COMMIT=fea5342874fecce9020b0580073962b1e4999b15
LLVM_MINGW=llvm-mingw-20261215-ucrt-ubuntu-22.04-x86_64
LLVM_MINGW_SHA256=7f4e94c4c3a22644d55d161c15c3c0cb4aae2373a83af87e460bb8c0af7058be

mkdir -p "$1"
out=$(realpath "$1")
shift
work=${WORK_DIR:-/tmp/track-mixer-ffmpeg}
jobs=${JOBS:-$(nproc)}
export SOURCE_DATE_EPOCH=0
mkdir -p "$work"
cd "$work"

download() {
    [ -f "$2" ] || curl -fsSL -o "$2" "$1"
    echo "$3  $2" | sha256sum -c --quiet
}

checkout() {
    [ -d "$1" ] && return
    git init -q "$1"
    git -C "$1" fetch -q --depth 1 "$2" "$3"
    git -C "$1" checkout -q FETCH_HEAD
}

download "https://ffmpeg.org/releases/ffmpeg-$FFMPEG.tar.xz" ffmpeg.tar.xz "$FFMPEG_SHA256"
download "https://github.com/mstorsjo/llvm-mingw/releases/download/${LLVM_MINGW:11:8}/$LLVM_MINGW.tar.xz" llvm-mingw.tar.xz "$LLVM_MINGW_SHA256"
[ -d "ffmpeg-$FFMPEG" ] || tar -xf ffmpeg.tar.xz
[ -d "$LLVM_MINGW" ] || tar -xf llvm-mingw.tar.xz
checkout x264 https://code.videolan.org/videolan/x264.git "$X264_COMMIT"
checkout dav1d https://code.videolan.org/videolan/dav1d.git "$DAV1D_COMMIT"
export PATH="$work/$LLVM_MINGW/bin:$PATH"

components=(
    --enable-protocol=file
    --enable-demuxer=mov,matroska,avi,asf,mpegts,mpegps,mpegvideo
    --enable-decoder=h264,hevc,libdav1d,vp8,vp9,mpeg4,mpeg1video,mpeg2video,msmpeg4v1,msmpeg4v2,msmpeg4v3,h263,wmv1,wmv2,wmv3,vc1,mjpeg,prores,dnxhd,ffv1,utvideo,rawvideo
    --enable-decoder=aac,aac_latm,mp1,mp2,mp3,ac3,eac3,opus,vorbis,flac,alac,dca,truehd,wmav1,wmav2,wmapro,wmalossless,adpcm_ms,adpcm_ima_wav
    --enable-decoder='pcm_*'
    --enable-parser='*'
    --enable-bsf='*'
    --enable-encoder=libx264,aac
    --enable-muxer=mp4,ipod,mov,matroska,mpegts
    --enable-filter=volume,alimiter,amix,aresample,aformat,anull,atrim,null,scale,format,trim,hflip,vflip,transpose,rotate
)

build() {
    local arch=$1 triple=$2 cpu=$3 prefix="$work/prefix-$1"
    local source_paths="-ffile-prefix-map=$work=."
    rm -rf "$prefix" "build-$arch"
    mkdir -p "$prefix" "build-$arch/x264" "build-$arch/ffmpeg"

    (cd "build-$arch/x264"
        local assembler=()
        [ "$arch" = arm64 ] || assembler=(AS=nasm)
        env "${assembler[@]}" CC="$triple-clang" ../../x264/configure --host="$triple" --cross-prefix="$triple-" \
            --prefix="$prefix" --enable-static --disable-cli --disable-opencl --extra-cflags="$source_paths"
        make -j"$jobs" install)

    cat > "build-$arch/cross.txt" <<CROSS
[binaries]
c = '$triple-clang'
ar = '$triple-ar'
strip = '$triple-strip'
windres = '$triple-windres'
nasm = 'nasm'
[host_machine]
system = 'windows'
cpu_family = '$cpu'
cpu = '$cpu'
endian = 'little'
CROSS
    meson setup "build-$arch/dav1d" dav1d --cross-file "build-$arch/cross.txt" --prefix "$prefix" --libdir lib \
        --buildtype release --default-library static -Denable_tools=false -Denable_tests=false -Dc_args="$source_paths"
    ninja -C "build-$arch/dav1d" -j"$jobs" install

    (cd "build-$arch/ffmpeg"
        PKG_CONFIG_LIBDIR="$prefix/lib/pkgconfig" "../../ffmpeg-$FFMPEG/configure" \
            --arch="$cpu" --target-os=mingw32 --enable-cross-compile --cross-prefix="$triple-" --cc="$triple-clang" \
            --pkg-config=pkg-config --pkg-config-flags=--static \
            --enable-gpl --enable-libx264 --enable-libdav1d \
            --disable-everything --disable-autodetect --disable-doc --disable-network --disable-debug \
            --disable-ffplay --disable-ffprobe --disable-avdevice \
            --extra-cflags="$source_paths" --extra-ldflags="-static -Wl,--no-insert-timestamp" \
            "${components[@]}" || { tail -30 ffbuild/config.log; exit 1; }
        make -j"$jobs" ffmpeg.exe)

    mkdir -p "$out/$arch"
    cp "build-$arch/ffmpeg/ffmpeg.exe" "$out/$arch/ffmpeg.exe"
}

for arch in "${@:-x64 x86 arm64}"; do
    for a in $arch; do
        case $a in
            x64) build x64 x86_64-w64-mingw32 x86_64 ;;
            x86) build x86 i686-w64-mingw32 x86 ;;
            arm64) build arm64 aarch64-w64-mingw32 aarch64 ;;
        esac
    done
done
