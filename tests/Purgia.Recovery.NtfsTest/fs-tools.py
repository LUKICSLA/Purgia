# Helpers for the recovery integration test.
#   fs-tools.py kill-mft <image> <name>         – destroys the MFT record(s) of a deleted file (simulates reuse)
#   fs-tools.py zero-fat32-hi <image>           – clears the high word of the first cluster in deleted FAT32 entries
#                                                  (what Windows does when it deletes a file)
import sys
cmd, img = sys.argv[1], sys.argv[2]
data = bytearray(open(img, "rb").read())
if cmd == "kill-mft":
    needle = sys.argv[3].encode("utf-16-le")
    killed = 0
    pos = data.find(needle)
    while pos >= 0:
        start = pos - pos % 1024
        if data[start:start + 4] == b"FILE":
            data[start:start + 1024] = bytes(1024)
            killed += 1
        pos = data.find(needle, pos + 1)
    print(f"killed {killed} MFT record(s) of {sys.argv[3]}")
elif cmd == "zero-fat32-hi":
    bps = int.from_bytes(data[11:13], "little"); spc = data[13]
    reserved = int.from_bytes(data[14:16], "little"); fats = data[16]
    fatsz = int.from_bytes(data[36:40], "little")
    data_start = (reserved + fats * fatsz) * bps
    n = 0
    for off in range(data_start, len(data) - 32, 32):
        e = data[off:off + 32]
        if e[0] == 0xE5 and all(0x20 <= b < 0x7F for b in e[1:11]) and e[11] != 0x0F and e[11] & 0x10 == 0 and (e[20] or e[21]):
            data[off + 20] = 0; data[off + 21] = 0; n += 1
    print(f"cleared the high word in {n} deleted entries")
elif cmd == "kill-fat-entry":
    name = sys.argv[3].encode("ascii")[1:]   # the first character of a deleted entry is 0xE5
    n = 0
    pos = data.find(b"\xe5" + name)
    while pos >= 0:
        if pos % 32 == 0:
            data[pos:pos + 32] = bytes(32); n += 1
        pos = data.find(b"\xe5" + name, pos + 1)
    print(f"destroyed {n} directory entr{'y' if n == 1 else 'ies'} of {sys.argv[3]}")
open(img, "wb").write(data)
