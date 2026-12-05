#!/usr/bin/env bash
# Builds FAT32 and exFAT test images in $1 (deleted files, a deleted folder, a fragmented file, Windows-style
# FAT32 deletion) and writes the expected SHA-256 lists. Requires mtools, dosfstools, exfatprogs, exfat-fuse.
set -euo pipefail
W="$1"; S="$W/samples"
cd "$(dirname "$0")"

# ---------------------------------------------------------------- FAT32 (512 B clusters → > 65535 clusters, uses the high word)
truncate -s 64M "$W/fat32.img"
mkfs.vfat -F 32 -s 1 -n FAT32TEST "$W/fat32.img" >/dev/null
export MTOOLS_SKIP_CHECK=1
M="-i $W/fat32.img"
# a live file in the first half pushes the test files above cluster 65535
head -c 36000000 /dev/zero > "$W/filler.bin"; mcopy $M "$W/filler.bin" ::/filler.bin
mmd $M ::/DCIM ::/DCIM/Trip
mcopy $M "$S/photo.jpg" "::/DCIM/Vacation photo 2026.jpg"
mcopy $M "$S/invoice.pdf" ::/invoice.pdf
mcopy $M "$S/screenshot.png" ::/DCIM/Trip/screenshot.png
mcopy $M "$S/report.docx" "::/DCIM/Trip/Quarterly report.docx"
# fragmentation: small files with gaps, then a large file that must flow through the gaps
mmd $M ::/small
for i in $(seq 1 300); do head -c 3000 /dev/urandom > "$W/s$i.bin"; mcopy $M "$W/s$i.bin" "::/small/s$i.bin"; done
# fill the rest of the card so that the only free space left are the gaps
n=0; for size in 1048576 65536 4096 512; do
  head -c $size /dev/zero > "$W/fill.bin"
  while mcopy $M "$W/fill.bin" "::/small/f$n.bin" 2>/dev/null; do n=$((n+1)); done
done
for i in $(seq 1 2 300); do mdel $M "::/small/s$i.bin"; done
mcopy $M "$S/clip.mp4" "::/DCIM/fragmented clip.mp4"
mcopy $M "$S/clip.webm" ::/DEEPVID.WEB
(cd "$S" && sha256sum photo.jpg invoice.pdf screenshot.png report.docx clip.mp4) \
  | sed 's#  photo.jpg#  Vacation photo 2026.jpg#; s#  report.docx#  Quarterly report.docx#; s#  clip.mp4#  fragmented clip.mp4#' > "$W/fat32.sha"
mdel $M "::/DCIM/Vacation photo 2026.jpg" ::/invoice.pdf "::/DCIM/fragmented clip.mp4"
mdeltree $M ::/DCIM/Trip
(cd "$S" && sha256sum clip.webm) | sed 's#  clip.webm#  DEEPVID.WEB#' > "$W/fat32.deep.sha"
mdel $M ::/DEEPVID.WEB
python3 fs-tools.py zero-fat32-hi "$W/fat32.img"
python3 fs-tools.py kill-fat-entry "$W/fat32.img" "DEEPVID WEB"

# ---------------------------------------------------------------- exFAT
truncate -s 64M "$W/exfat.img"
mkfs.exfat -L EXFATTEST "$W/exfat.img" >/dev/null
mkdir -p "$W/mx"
LOOP=$(losetup -f --show "$W/exfat.img")
mount.exfat-fuse "$LOOP" "$W/mx" -o rw >/dev/null 2>&1
mkdir -p "$W/mx/Camera/Album"
cp "$S/photo.jpg" "$W/mx/Camera/IMG_0001.jpg"
cp "$S/tone.wav" "$W/mx/Camera/Voice memo.wav"
cp "$S/anim.gif" "$W/mx/Camera/Album/animation.gif"
mkdir "$W/mx/small"
for i in $(seq 1 200); do head -c 20000 /dev/urandom > "$W/mx/small/s$i.bin"; done
sync
n=0; for bs in 1048576 65536 4096; do
  while dd if=/dev/zero of="$W/mx/small/f$n.bin" bs=$bs count=1 status=none 2>/dev/null && sync; do n=$((n+1)); done
  rm -f "$W/mx/small/f$n.bin"
done
sync
for i in $(seq 1 2 200); do rm "$W/mx/small/s$i.bin"; done
sync
cp "$S/clip.webm" "$W/mx/Camera/fragmented.webm"
cp "$S/bitmap.bmp" "$W/mx/Camera/fragmented.bmp"
sync
(cd "$S" && sha256sum photo.jpg tone.wav anim.gif clip.webm bitmap.bmp) \
  | sed 's#  photo.jpg#  IMG_0001.jpg#; s#  tone.wav#  Voice memo.wav#; s#  anim.gif#  animation.gif#; s#  clip.webm#  fragmented.webm#; s#  bitmap.bmp#  fragmented.bmp#' > "$W/exfat.sha"
rm "$W/mx/Camera/IMG_0001.jpg" "$W/mx/Camera/Voice memo.wav" "$W/mx/Camera/fragmented.webm" "$W/mx/Camera/fragmented.bmp"
rm -r "$W/mx/Camera/Album"
sync
umount "$W/mx"
losetup -d "$LOOP"
