# Generates real sample files for the deep-scan integration test.
import sys, os, zipfile, random, sqlite3
from PIL import Image
out = sys.argv[1]; os.makedirs(out, exist_ok=True)
random.seed(42)
img = Image.new("RGB", (640, 480))
px = img.load()
for y in range(480):
    for x in range(640):
        px[x, y] = ((x * 3 + y) % 256, (y * 5) % 256, random.randrange(256))
img.save(f"{out}/photo.jpg", quality=90)
img.resize((320, 240)).save(f"{out}/screenshot.png")
img.resize((160, 120)).convert("P").save(f"{out}/anim.gif")
img.resize((100, 80)).save(f"{out}/bitmap.bmp")
with zipfile.ZipFile(f"{out}/report.docx", "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr("[Content_Types].xml", "<Types/>"); z.writestr("word/document.xml", "<w:document>" + "x" * 50000 + "</w:document>")
    z.writestr("word/media/image1.bin", os.urandom(30000))
pdf = b"%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n" + b"% filler " * 4000 + b"\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n"
open(f"{out}/invoice.pdf", "wb").write(pdf)
img.resize((300, 200)).save(f"{out}/scan.tif", compression="tiff_lzw")
db = sqlite3.connect(f"{out}/library.sqlite")
db.execute("create table books(id integer primary key, title text)")
db.executemany("insert into books(title) values(?)", [("Book %d " % i + "x" * 80,) for i in range(2000)])
db.commit(); db.close()
