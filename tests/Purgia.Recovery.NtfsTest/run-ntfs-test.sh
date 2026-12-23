#!/usr/bin/env bash
# File recovery integration test on real NTFS images written by the ntfs-3g driver.
#   1) normal scan: deleted files are found in the MFT and recovered byte-for-byte; an overwritten file is detected
#   2) deep scan: the MFT records of deleted files are reused, so only file carving can find them
#   3) drive image: a sector copy of the volume is identical to the source
#   4) a heavily fragmented NTFS file ($ATTRIBUTE_LIST with data runs and name in extension records)
#   5) FAT32 (incl. Windows-style cleared high word) and exFAT: names, deleted folders, fragmented files;
#      a fragmented video whose directory entry is destroyed is reassembled by the deep scan
#   6) a disk without a partition table: lost NTFS and FAT32 partitions are found and scanned; an emptied
#      Recycle Bin file gets its original name back from its $I file
# Requires Linux, root, ntfs-3g (mkntfs), FUSE, loop devices, python3 + Pillow, ffmpeg, mtools, dosfstools,
# exfatprogs and exfat-fuse.
set -euo pipefail
cd "$(dirname "$0")"
W=$(mktemp -d)
trap 'umount "$W/mnt" 2>/dev/null || true; rm -rf "$W"' EXIT

# ---------------------------------------------------------------- fast scan: file table against a normal walk
mkdir "$W/fast" && bash ./table-test.sh "$W/fast" && rm -r "$W/fast"

# ---------------------------------------------------------------- image 1: MFT recovery
truncate -s 128M "$W/disk.img"
mkntfs -F -f -q -L TEST "$W/disk.img" >/dev/null 2>&1
mkdir "$W/mnt" && ntfs-3g "$W/disk.img" "$W/mnt"
mkdir -p "$W/mnt/Documents/Projects" "$W/mnt/Photos"
printf 'A small file stored directly in the MFT.\n' > "$W/mnt/Documents/note.txt"
head -c 3500000 /dev/urandom > "$W/mnt/Photos/holiday.jpg"
head -c 777777  /dev/urandom > "$W/mnt/Documents/Projects/sheet.xlsx"
head -c 200000  /dev/zero    > "$W/mnt/trimmed.bin"
printf 'x' > "$W/mnt/dummy.txt"
head -c 200000 /dev/urandom > "$W/mnt/overwritten.docx"
sync
(cd "$W/mnt" && sha256sum Documents/note.txt Photos/holiday.jpg Documents/Projects/sheet.xlsx) > "$W/expected.sha"
# delete overwritten.docx and fill the disk – a new file must take over its freed clusters
rm "$W/mnt/dummy.txt" "$W/mnt/overwritten.docx"; sync
dd if=/dev/zero of="$W/mnt/filler.dat" bs=1M status=none 2>/dev/null || true; sync
# delete the files we want to recover (nothing is written afterwards)
rm "$W/mnt/Documents/note.txt" "$W/mnt/Photos/holiday.jpg" "$W/mnt/Documents/Projects/sheet.xlsx" "$W/mnt/trimmed.bin"
sync
umount "$W/mnt"

# ---------------------------------------------------------------- image 2: deep scan (carving)
python3 make-samples.py "$W/samples"
ffmpeg -loglevel error -y -f lavfi -i testsrc=duration=2:size=320x240:rate=15 -pix_fmt yuv420p "$W/samples/clip.mp4"
ffmpeg -loglevel error -y -f lavfi -i sine=frequency=440:duration=1 "$W/samples/tone.wav"
ffmpeg -loglevel error -y -f lavfi -i testsrc=duration=1:size=160x120:rate=10 -c:v libvpx -b:v 200k "$W/samples/clip.webm"
ffmpeg -loglevel error -y -f lavfi -i sine=frequency=330:duration=2 -metadata title=Song -id3v2_version 3 -b:a 128k "$W/samples/song.mp3"
(cd "$W/samples" && sha256sum *) > "$W/carve.sha"

truncate -s 64M "$W/carve.img"
mkntfs -F -f -q -L CARVE "$W/carve.img" >/dev/null 2>&1
ntfs-3g "$W/carve.img" "$W/mnt"
mkdir "$W/mnt/Camera"
cp "$W/samples/"* "$W/mnt/Camera/"
sync
rm -r "$W/mnt/Camera"; sync
# many tiny (MFT-resident) files reuse the freed MFT records but not the freed clusters
mkdir "$W/mnt/tiny"
for i in $(seq 1 400); do printf "$i" > "$W/mnt/tiny/t$i.txt"; done
sync
umount "$W/mnt"

# ---------------------------------------------------------------- image 3: heavily fragmented files
# a 9.5 MB file in hundreds of small gaps needs an $ATTRIBUTE_LIST (its runs and name move to extension records)
truncate -s 96M "$W/frag.img"
mkntfs -F -f -q -L FRAG "$W/frag.img" >/dev/null 2>&1
ntfs-3g "$W/frag.img" "$W/mnt"
mkdir "$W/mnt/small"
for i in $(seq 1 2500); do head -c 8192 /dev/urandom > "$W/mnt/small/s$i"; done
n=0; for bs in 1048576 65536 4096; do
  while dd if=/dev/zero of="$W/mnt/fill$n" bs=$bs count=1 status=none 2>/dev/null; do n=$((n+1)); done
  rm -f "$W/mnt/fill$n"
done
sync
for i in $(seq 1 2 2500); do rm "$W/mnt/small/s$i"; done
sync
head -c 9500000 /dev/urandom > "$W/mnt/big.bin"
sync
(cd "$W/mnt" && sha256sum big.bin) > "$W/frag.sha"
rm "$W/mnt/big.bin"
sync
umount "$W/mnt"

# ---------------------------------------------------------------- images 4–5: FAT32 and exFAT
bash ./fat-test.sh "$W"

# ---------------------------------------------------------------- image 6: lost partitions (no partition table) + emptied Recycle Bin
truncate -s 64M "$W/lostntfs.img"
mkntfs -F -f -q -L LOSTNTFS "$W/lostntfs.img" >/dev/null 2>&1
ntfs-3g "$W/lostntfs.img" "$W/mnt"
head -c 300000 /dev/urandom > "$W/mnt/lost-data.bin"; sync
(cd "$W/mnt" && sha256sum lost-data.bin) > "$W/lost.sha"
rm "$W/mnt/lost-data.bin"; sync
umount "$W/mnt"
truncate -s 40M "$W/lostfat.img"
mkfs.vfat -F 32 -s 1 -n LOSTFAT "$W/lostfat.img" >/dev/null
python3 -c '
import struct, sys
p = "C:\\Users\\me\\Documents\\Budget 2026.xlsx\0"
open(sys.argv[1], "wb").write(struct.pack("<qqqi", 2, 30472, 134090000000000000, len(p)) + p.encode("utf-16-le"))' "$W/ifile.bin"
F="-i $W/lostfat.img"
mmd $F '::/$Recycle.Bin' '::/$Recycle.Bin/S-1-5-21-1'
mcopy $F "$W/ifile.bin" '::/$Recycle.Bin/S-1-5-21-1/$IAB12CD.xlsx'
mcopy $F "$W/samples/report.docx" '::/$Recycle.Bin/S-1-5-21-1/$RAB12CD.xlsx'
(cd "$W/samples" && sha256sum report.docx) | sed 's#  report.docx#  Budget 2026.xlsx#' >> "$W/lost.sha"
mdel $F '::/$Recycle.Bin/S-1-5-21-1/$IAB12CD.xlsx' '::/$Recycle.Bin/S-1-5-21-1/$RAB12CD.xlsx'
truncate -s 128M "$W/lost.img"
dd if="$W/lostntfs.img" of="$W/lost.img" bs=1M seek=1 conv=notrunc status=none
dd if="$W/lostfat.img" of="$W/lost.img" bs=1M seek=80 conv=notrunc status=none

dotnet run -c Release -- "$W/disk.img" "$W/expected.sha" "$W/out" "$W/carve.img" "$W/carve.sha" \
  "$W/frag.img" "$W/frag.sha" \
  "$W/fat32.img" "$W/fat32.sha" "$W/fat32.img" "$W/fat32.deep.sha" "$W/exfat.img" "$W/exfat.sha" \
  "$W/lost.img" "$W/lost.sha"
