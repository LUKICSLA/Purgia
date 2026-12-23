#!/usr/bin/env bash
# The fast scan (MftIndex) has to see exactly what a normal walk of the mounted volume sees.
# Usage: table-test.sh <work folder>; needs root and ntfs-3g
set -euo pipefail
cd "$(dirname "$0")"
W=$1; M="$W/table"; I="$W/table.img"
mkdir -p "$M"
truncate -s 400M "$I"
mkntfs -F -f -q -L TABLE "$I" >/dev/null 2>&1
ntfs-3g -o streams_interface=xattr "$I" "$M"
trap 'umount "$M" 2>/dev/null || true' EXIT

# many files and folders, names in several alphabets, file sizes inside and outside the MFT record
python3 - "$M" <<'PY'
import os, random, sys
root = sys.argv[1]; r = random.Random(7)
for d in range(300):
    p = f"{root}/tree/d{d % 7}/priečinok {d % 40}/m-{d}"
    os.makedirs(p, exist_ok=True)
    for f in range(12):
        open(f"{p}/súbor {f} 文件.{r.choice(['txt', 'LOG', 'jpg', 'bin'])}", "wb").write(bytes(r.choice([0, 1, 300, 690, 1000, 5000, 70000])))
os.makedirs(f"{root}/long/" + "/".join(["x" * 60] * 12))
open(f"{root}/long/" + "/".join(["x" * 60] * 12) + "/deep.txt", "w").write("deep")
os.makedirs(f"{root}/links")
open(f"{root}/links/original.bin", "wb").write(bytes(20000))
for i in range(60): os.link(f"{root}/links/original.bin", f"{root}/links/a rather long name of a hard link number {i}.bin")  # needs extension records
os.link(f"{root}/links/original.bin", f"{root}/tree/linked elsewhere.bin")
with open(f"{root}/sparse.bin", "wb") as f: f.seek(50_000_000); f.write(b"end")
os.makedirs(f"{root}/streams")
open(f"{root}/streams/with stream.txt", "wb").write(bytes(1234))
os.setxattr(f"{root}/streams/with stream.txt", "user.hidden", bytes(40000))
# what the other searches look for: empty folders, build output, leftovers, app caches, photos
def put(path, size=100, days=40):
    p = f"{root}/{path}"; os.makedirs(os.path.dirname(p), exist_ok=True); open(p, "wb").write(bytes(size))
    t = 1790000000 - days * 86400; os.utime(p, (t, t))
for i in range(30): os.makedirs(f"{root}/empty/e{i}/a/b"); os.makedirs(f"{root}/empty/keep/k{i}")
put("empty/e3/a/file.txt"); put("empty/e4/desktop.ini"); os.makedirs(f"{root}/empty/e5/link")
put("code/App/App.csproj"); put("code/App/bin/Debug/app.dll", 70000); put("code/App/obj/x.json"); put("code/web/package.json")
for i in range(50): put(f"code/web/node_modules/lib{i}/index.js", 900)
put("code/other/bin/not-a-build.txt")
for n in ["a.tmp", "b.TEMP", "movie.crdownload", "~$letter.docx", "Thumbs.db", "crash.dmp", "sub/deep/old.tmp", ".git/skip.tmp", "node_modules/skip.tmp"]: put(f"mess/{n}")
put("FOUND.000/FILE0001.CHK"); put("mess/FILE0002.CHK")
put("appdata/Vendor/Tool/Cache/index"); put("appdata/Vendor/Tool/Cache/data_0", 5000); put("appdata/Fake/Cache/readme.txt")
for i in range(8): put(f"photos/p{i}/IMG_{i}.JPG", 2000 + i // 2)
PY
# a file in hundreds of fragments: its $DATA moves to extension records
mkdir "$M/frag" "$M/small"
for i in $(seq 1 1500); do head -c 8192 /dev/zero > "$M/small/s$i"; done
n=0; for bs in 1048576 65536 4096; do
  while dd if=/dev/zero of="$M/fill$n" bs=$bs count=1 status=none 2>/dev/null; do n=$((n+1)); done; rm -f "$M/fill$n"
done
sync; for i in $(seq 1 2 1500); do rm "$M/small/s$i"; done; sync
head -c 5000000 /dev/zero > "$M/frag/pieces.bin"; sync
rm -f "$M"/fill*
# deleted and reused records
mkdir "$M/gone"; for i in $(seq 1 200); do echo "$i" > "$M/gone/g$i"; done; rm -r "$M/gone"; for i in $(seq 1 50); do echo "$i" > "$M/new$i.txt"; done
# junction (IO_REPARSE_TAG_MOUNT_POINT to C:\Users) and a file compressed by Windows (WOF - Windows shows a normal file, Linux does not)
mkdir "$M/junction" "$M/wof"; head -c 3000 /dev/zero > "$M/wof/compressed.exe"
python3 - "$M" <<'PY'
import os, struct, sys
t = "\\??\\C:\\Users".encode("utf-16-le"); p = "C:\\Users".encode("utf-16-le")
body = struct.pack("<HHHH", 0, len(t), len(t) + 2, len(p)) + t + b"\0\0" + p + b"\0\0"
for d in ["/junction", "/empty/e5/link"]:
    os.setxattr(sys.argv[1] + d, "system.ntfs_reparse_data", struct.pack("<IHH", 0xA0000003, len(body), 0) + body)
wof = struct.pack("<IIII", 1, 2, 1, 0)
os.setxattr(sys.argv[1] + "/wof/compressed.exe", "system.ntfs_reparse_data", struct.pack("<IHH", 0x80000017, len(wof), 0) + wof)
PY
sync; umount "$M"; ntfs-3g -o ro "$I" "$M"
# the first run listed is the $ATTRIBUTE_LIST of the file, the others are its content
RUNS=$(($(ntfsinfo -f -v -F frag/pieces.bin "$I" 2>/dev/null | grep -cE "0x[0-9a-f]+\s+0x[0-9a-f]+\s+0x[0-9a-f]+") - 1))
dotnet run -c Release -- --table "$I" "$M" "$RUNS"
umount "$M"; trap - EXIT
