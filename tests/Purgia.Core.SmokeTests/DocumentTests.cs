using Purgia.Core.Analysis;
using Purgia.Core.IO;
using static TestKit;

static class DocumentTests
{
    public static void Unusual()
    {
        Console.WriteLine("Documents with unusual metadata:");
        var bomDoc = P("bom.docx");
        using (var za = System.IO.Compression.ZipFile.Open(bomDoc, System.IO.Compression.ZipArchiveMode.Create))
        using (var s = za.CreateEntry("docProps/core.xml").Open())
            s.Write(Cat(new byte[] { 0xEF, 0xBB, 0xBF }, Ascii("<?xml version=\"1.0\" encoding=\"utf-8\"?><cp xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:creator>Jana</dc:creator></cp>")));
        bool bomSeen = Purgia.Core.Analysis.DocumentMetadata.Inspect(bomDoc) is { HasPersonal: true };
        Check(bomSeen && Purgia.Core.Analysis.DocumentMetadata.Clean(bomDoc).Changed && Purgia.Core.Analysis.DocumentMetadata.Inspect(bomDoc) is { HasPersonal: false },
              "docx whose properties start with a byte order mark");

        var refPdf = P("ref.pdf");
        File.WriteAllText(refPdf, "%PDF-1.4\n1 0 obj\n<< /Author 2 0 R /Creator 4 0 R /Title (x) >>\nendobj\n2 0 obj\n(Jana \\(N\\) Nova)\nendobj\n4 0 obj <4A616E61>\nendobj\n12 0 obj\n(other)\nendobj\ntrailer << /Info 1 0 R >>\n%%EOF");
        long refLength = new FileInfo(refPdf).Length;
        bool refSeen = Purgia.Core.Analysis.DocumentMetadata.Inspect(refPdf) is { HasPersonal: true };
        var refClean = Purgia.Core.Analysis.DocumentMetadata.Clean(refPdf);
        var refText = File.ReadAllText(refPdf);
        Check(refSeen && refClean.Changed && !refText.Contains("Jana") && !refText.Contains("4A616E61") && refText.Contains("(other)") && new FileInfo(refPdf).Length == refLength
              && Purgia.Core.Analysis.DocumentMetadata.Inspect(refPdf) is { HasPersonal: false }, "pdf author stored as an object of its own is found and blanked");

        byte[] Flate(string text)
        {
            using var ms = new MemoryStream();
            using (var z = new System.IO.Compression.ZLibStream(ms, System.IO.Compression.CompressionLevel.Optimal, true)) z.Write(Ascii(text));
            return ms.ToArray();
        }
        byte[] XmpPdf(byte[] packed, string filter) => Cat(Ascii($"%PDF-1.5\n3 0 obj\n<< /Type /Metadata /Subtype /XML /Filter {filter} /Length {packed.Length} >>\nstream\n"), packed, Ascii("\nendstream\nendobj\n%%EOF"));
        var packedXmp = Flate("<x:xmpmeta xmlns:x='a'><dc:creator xmlns:dc='http://purl.org/dc/elements/1.1/'>Jana Nova</dc:creator></x:xmpmeta>");
        var xmpPdf = P("xmp.pdf");
        File.WriteAllBytes(xmpPdf, XmpPdf(packedXmp, "/FlateDecode"));
        long xmpLength = new FileInfo(xmpPdf).Length;
        bool packedSeen = Purgia.Core.Analysis.DocumentMetadata.Inspect(xmpPdf) is { HasPersonal: true };
        var packedClean = Purgia.Core.Analysis.DocumentMetadata.Clean(xmpPdf);
        Check(packedSeen && packedClean.Changed && new FileInfo(xmpPdf).Length == xmpLength && Purgia.Core.Analysis.DocumentMetadata.Inspect(xmpPdf) is { HasPersonal: false },
              "pdf with compressed XMP is read and cleaned " + packedClean);
        File.WriteAllBytes(xmpPdf, XmpPdf(Ascii("something"), "/LZWDecode"));
        Check(Purgia.Core.Analysis.DocumentMetadata.Inspect(xmpPdf) is { Warnings.Count: > 0 }, "pdf metadata Purgia cannot read is said, not passed over");
        var lockedDoc = P("readonly.pdf");
        File.WriteAllText(lockedDoc, "old");
        File.SetAttributes(lockedDoc, FileAttributes.ReadOnly);
        bool readOnlyKept = false;
        try { SafeReplace.Write(lockedDoc, Ascii("new")); } catch (UnauthorizedAccessException) { readOnlyKept = true; }
        File.SetAttributes(lockedDoc, FileAttributes.Normal);
        Check(readOnlyKept && File.ReadAllText(lockedDoc) == "old" && !File.Exists(SafeReplace.TempFor(lockedDoc)), "a read-only file is not replaced and no temporary file stays");
    }

    public static void Metadata()
    {
        {
            var md = Path.Combine(Root, "meta"); Directory.CreateDirectory(md);
            void Zip(string file, params (string Name, string Text)[] entries)
            {
                using var fs = File.Create(file);
                using var z = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Create);
                foreach (var (n, t) in entries)
                {
                    var e = z.CreateEntry(n, n == "mimetype" ? System.IO.Compression.CompressionLevel.NoCompression : System.IO.Compression.CompressionLevel.Optimal);
                    using var w = new StreamWriter(e.Open(), new System.Text.UTF8Encoding(false)); w.Write(t);
                }
            }
            string ZipText(string file, string name)
            {
                using var z = System.IO.Compression.ZipFile.OpenRead(file);
                var e = z.GetEntry(name); if (e is null) return "<missing>";
                using var r = new StreamReader(e.Open()); return r.ReadToEnd();
            }
            var mDocx = Path.Combine(md, "report.docx");
            Zip(mDocx,
                ("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"),
                ("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"word/document.xml\" Type=\"x\"/><Relationship Id=\"rId2\" Target=\"docProps/thumbnail.jpeg\" Type=\"t\"/></Relationships>"),
                ("docProps/core.xml", "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\"><dc:creator>John Smith</dc:creator><cp:lastModifiedBy>Jane Doe</cp:lastModifiedBy><dc:title>Budget</dc:title><dcterms:created>2024-01-02T03:04:05Z</dcterms:created></cp:coreProperties>"),
                ("docProps/app.xml", "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/extended-properties\"><Application>Microsoft Office Word</Application><Company>ACME Corp</Company><TotalTime>42</TotalTime></Properties>"),
                ("docProps/custom.xml", "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/custom-properties\"><property name=\"Client\"><vt:lpwstr xmlns:vt=\"v\">Mega Bank</vt:lpwstr></property></Properties>"),
                ("docProps/thumbnail.jpeg", "jpegdata"),
                ("word/document.xml", "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:ins w:author=\"Jane Doe\" w:id=\"1\"><w:r><w:t>Secret plan</w:t></w:r></w:ins></w:p></w:body></w:document>"),
                ("word/comments.xml", "<w:comments xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:comment w:author=\"Bob Lee\" w:initials=\"BL\"><w:p/></w:comment></w:comments>"));
            var dm = Purgia.Core.Analysis.DocumentMetadata.Inspect(mDocx)!;
            string F(Purgia.Core.Analysis.DocMeta m, string name) => m.Fields.FirstOrDefault(f => f.Name == name)?.Value ?? "";
            bool beforeOk = F(dm, "Author") == "John Smith" && F(dm, "Last saved by") == "Jane Doe" && F(dm, "Company") == "ACME Corp" && F(dm, "Custom: Client") == "Mega Bank"
                && F(dm, "Comment and change authors").Contains("Bob Lee") && F(dm, "Comment and change authors").Contains("Jane Doe") && dm.Warnings.Any(w => w.Contains("preview"));
            var (dchanged, _) = Purgia.Core.Analysis.DocumentMetadata.Clean(mDocx);
            var dm2 = Purgia.Core.Analysis.DocumentMetadata.Inspect(mDocx)!;
            Check(beforeOk && dchanged && dm2.Error is null && !dm2.HasPersonal && F(dm2, "Created").StartsWith("2024") && ZipText(mDocx, "docProps/thumbnail.jpeg") == "<missing>"
                  && !ZipText(mDocx, "_rels/.rels").Contains("thumbnail") && ZipText(mDocx, "word/document.xml").Contains("Secret plan") && ZipText(mDocx, "word/document.xml").Contains("w:author=\"Author\""),
                "metadata: Word author, company, custom fields, comment and change authors and preview removed; text kept");

            var odt = Path.Combine(md, "letter.odt");
            Zip(odt,
                ("mimetype", "application/vnd.oasis.opendocument.text"),
                ("META-INF/manifest.xml", "<manifest:manifest xmlns:manifest=\"urn:oasis:names:tc:opendocument:xmlns:manifest:1.0\"><manifest:file-entry manifest:full-path=\"/\"/><manifest:file-entry manifest:full-path=\"Thumbnails/thumbnail.png\"/></manifest:manifest>"),
                ("meta.xml", "<office:document-meta xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:meta=\"urn:oasis:names:tc:opendocument:xmlns:meta:1.0\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><office:meta><meta:initial-creator>Eva Novak</meta:initial-creator><dc:creator>Eva Novak</dc:creator><meta:generator>LibreOffice/7.6</meta:generator></office:meta></office:document-meta>"),
                ("content.xml", "<office:document-content xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><office:annotation><dc:creator>Peter Kral</dc:creator></office:annotation></office:document-content>"),
                ("Thumbnails/thumbnail.png", "png"));
            var om = Purgia.Core.Analysis.DocumentMetadata.Inspect(odt)!;
            bool obefore = F(om, "Author") == "Eva Novak" && F(om, "Comment and change authors") == "Peter Kral";
            Purgia.Core.Analysis.DocumentMetadata.Clean(odt);
            var om2 = Purgia.Core.Analysis.DocumentMetadata.Inspect(odt)!;
            using (var oz = System.IO.Compression.ZipFile.OpenRead(odt))
                Check(obefore && !om2.HasPersonal && oz.Entries[0].FullName == "mimetype" && oz.Entries[0].CompressedLength == oz.Entries[0].Length
                      && ZipText(odt, "Thumbnails/thumbnail.png") == "<missing>" && !ZipText(odt, "META-INF/manifest.xml").Contains("Thumbnails") && F(om2, "Application").StartsWith("LibreOffice"),
                    "metadata: OpenDocument author, comment authors and preview removed; mimetype stays first and stored");

            var mPdf = Path.Combine(md, "contract.pdf");
            var pdfText = "%PDF-1.7\n1 0 obj\n<< /Type /Catalog /Metadata 3 0 R >>\nendobj\n" +
                "2 0 obj\n<< /Author (John \\(JS\\) Smith) /Title <FEFF0042007500640067006500740020> /Producer (Acrobat) /CreationDate (D:20240131120000+01'00') >>\nendobj\n" +
                "3 0 obj\n<< /Type /Metadata /Subtype /XML /Length 300 >>\nstream\n<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
                "<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\" xmlns:pdfaid=\"http://www.aiim.org/pdfa/ns/id/\" xmp:CreatorTool=\"Word\" pdfaid:part=\"2\">" +
                "<dc:creator><rdf:Seq><rdf:li>John Smith</rdf:li></rdf:Seq></dc:creator></rdf:Description></rdf:RDF></x:xmpmeta>\nendstream\nendobj\n" +
                "trailer\n<< /Root 1 0 R /Info 2 0 R >>\n%%EOF\n";
            File.WriteAllText(mPdf, pdfText, System.Text.Encoding.Latin1);
            var pm = Purgia.Core.Analysis.DocumentMetadata.Inspect(mPdf)!;
            bool pbefore = F(pm, "Author") == "John (JS) Smith" && F(pm, "Title") == "Budget" && F(pm, "Created") == "2024-01-31 12:00" && F(pm, "Author (XMP)") == "John Smith";
            long plen = new FileInfo(mPdf).Length;
            var (pchanged, _) = Purgia.Core.Analysis.DocumentMetadata.Clean(mPdf);
            var after = File.ReadAllText(mPdf, System.Text.Encoding.Latin1);
            var pm2 = Purgia.Core.Analysis.DocumentMetadata.Inspect(mPdf)!;
            Check(pbefore && pchanged && new FileInfo(mPdf).Length == plen && !after.Contains("Smith") && !after.Contains("Acrobat") && after.Contains("pdfaid:part=\"2\"")
                  && after.Contains("/Author (") && after.IndexOf("3 0 obj") == pdfText.IndexOf("3 0 obj") && !pm2.HasPersonal,
                "metadata: PDF author, title and XMP blanked in place - same length, objects stay where the index says, PDF/A mark kept");

            // Word 97-2003: a minimal compound file with a summary stream in the mini stream
            static byte[] PropSet(params (int Id, uint Type, byte[] Value)[] props)
            {
                var set = new List<byte>();
                int headerLen = 8 + props.Length * 8;
                var values = new List<byte>(); var offsets = new List<int>();
                foreach (var p in props)
                {
                    offsets.Add(headerLen + values.Count);
                    values.AddRange(BitConverter.GetBytes(p.Type)); values.AddRange(p.Value);
                    while (values.Count % 4 != 0) values.Add(0);
                }
                set.AddRange(BitConverter.GetBytes(headerLen + values.Count)); set.AddRange(BitConverter.GetBytes(props.Length));
                for (int kk = 0; kk < props.Length; kk++) { set.AddRange(BitConverter.GetBytes(props[kk].Id)); set.AddRange(BitConverter.GetBytes(offsets[kk])); }
                set.AddRange(values);
                var s = new List<byte> { 0xFE, 0xFF, 0, 0, 0, 0, 0, 0 }; s.AddRange(new byte[16]); s.AddRange(BitConverter.GetBytes(1));
                s.AddRange(new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9").ToByteArray()); s.AddRange(BitConverter.GetBytes(48));
                s.AddRange(set);
                return s.ToArray();
            }
            static byte[] Lpstr(string t) { var b = System.Text.Encoding.Latin1.GetBytes(t + "\0"); return BitConverter.GetBytes(b.Length).Concat(b).ToArray(); }
            var summary = PropSet((1, 2, BitConverter.GetBytes((short)1252).Concat(new byte[2]).ToArray()), (2, 30, Lpstr("Offer")), (4, 30, Lpstr("Karol Maly")), (8, 30, Lpstr("Zuzana Velka")),
                (12, 64, BitConverter.GetBytes(new DateTime(2023, 5, 6, 7, 8, 0, DateTimeKind.Utc).ToFileTimeUtc())));
            int miniSectors = (summary.Length + 63) / 64;
            var cfb = new byte[512 * 5];
            void W32(int at, uint v) => BitConverter.GetBytes(v).CopyTo(cfb, at);
            new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(cfb, 0);
            BitConverter.GetBytes((ushort)0x3E).CopyTo(cfb, 0x18); BitConverter.GetBytes((ushort)3).CopyTo(cfb, 0x1A); BitConverter.GetBytes((ushort)0xFFFE).CopyTo(cfb, 0x1C);
            BitConverter.GetBytes((ushort)9).CopyTo(cfb, 0x1E); BitConverter.GetBytes((ushort)6).CopyTo(cfb, 0x20);
            W32(0x2C, 1); W32(0x30, 1); W32(0x38, 4096); W32(0x3C, 2); W32(0x40, 1); W32(0x44, 0xFFFFFFFE); W32(0x48, 0);
            for (int kk = 0; kk < 109; kk++) W32(0x4C + kk * 4, kk == 0 ? 0u : 0xFFFFFFFF);
            int sec(int n) => 512 * (n + 1);
            for (int kk = 0; kk < 128; kk++) W32(sec(0) + kk * 4, 0xFFFFFFFF);
            W32(sec(0), 0xFFFFFFFD); W32(sec(0) + 4, 0xFFFFFFFE); W32(sec(0) + 8, 0xFFFFFFFE); W32(sec(0) + 12, 0xFFFFFFFE);
            void Dir(int idx, string name, byte type, uint start, uint size)
            {
                int e = sec(1) + idx * 128;
                var nb = System.Text.Encoding.Unicode.GetBytes(name + "\0"); nb.CopyTo(cfb, e);
                BitConverter.GetBytes((ushort)nb.Length).CopyTo(cfb, e + 0x40); cfb[e + 0x42] = type;
                W32(e + 0x44, 0xFFFFFFFF); W32(e + 0x48, 0xFFFFFFFF); W32(e + 0x4C, idx == 0 ? 1u : 0xFFFFFFFF); W32(e + 0x74, start); W32(e + 0x78, size);
            }
            Dir(0, "Root Entry", 5, 3, (uint)(miniSectors * 64)); Dir(1, "\u0005SummaryInformation", 2, 0, (uint)summary.Length);
            for (int kk = 0; kk < 128; kk++) W32(sec(2) + kk * 4, kk < miniSectors - 1 ? (uint)(kk + 1) : kk == miniSectors - 1 ? 0xFFFFFFFE : 0xFFFFFFFF);
            summary.CopyTo(cfb, sec(3));
            var doc = Path.Combine(md, "old.doc"); File.WriteAllBytes(doc, cfb);
            var wm = Purgia.Core.Analysis.DocumentMetadata.Inspect(doc)!;
            bool wbefore = F(wm, "Author") == "Karol Maly" && F(wm, "Last saved by") == "Zuzana Velka" && F(wm, "Title") == "Offer" && F(wm, "Created").StartsWith("2023-05-06");
            Purgia.Core.Analysis.DocumentMetadata.Clean(doc);
            var wm2 = Purgia.Core.Analysis.DocumentMetadata.Inspect(doc)!;
            Check(wbefore && wm2.Error is null && F(wm2, "Author") == "" && F(wm2, "Last saved by") == "" && F(wm2, "Title") == "Offer" && new FileInfo(doc).Length == cfb.Length,
                $"metadata: Word 97-2003 author and last saved by blanked in place ({wm.Error ?? "ok"})");

            var broken = Path.Combine(md, "broken.doc"); File.WriteAllBytes(broken, cfb[..700]);
            string brokenError = "";
            try { Purgia.Core.Analysis.DocumentMetadata.Clean(broken); } catch (InvalidDataException ex) { brokenError = ex.Message; }
            Check(brokenError.Length > 0, "metadata: a damaged Word 97-2003 file is reported and does not stop the others");

            byte[] Chunk(string type, byte[] data) => BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(data.Length)).Concat(System.Text.Encoding.ASCII.GetBytes(type)).Concat(data).Concat(new byte[4]).ToArray();
            var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.Concat(Chunk("IHDR", new byte[13])).Concat(Chunk("tEXt", System.Text.Encoding.Latin1.GetBytes("Author\0Lukas")))
                .Concat(Chunk("IDAT", new byte[] { 1, 2, 3 })).Concat(Chunk("IEND", Array.Empty<byte>())).ToArray();
            var pngm = new Purgia.Core.Analysis.DocMeta { Path = "x.png", Kind = "PNG" };
            Purgia.Core.Analysis.DocumentMetadata.InspectPng(png, pngm);
            var cleanPng = Purgia.Core.Analysis.DocumentMetadata.CleanPng(png)!;
            byte[] Riff(string type, byte[] data) => System.Text.Encoding.ASCII.GetBytes(type).Concat(BitConverter.GetBytes(data.Length)).Concat(data).Concat(data.Length % 2 == 1 ? new byte[1] : Array.Empty<byte>()).ToArray();
            var body = System.Text.Encoding.ASCII.GetBytes("WEBP").Concat(Riff("VP8X", new byte[] { 0x0C, 0, 0, 0, 0, 0, 0, 0, 0, 0 })).Concat(Riff("VP8 ", new byte[] { 9, 9, 9 }))
                .Concat(Riff("EXIF", new byte[] { 1, 2 })).Concat(Riff("XMP ", new byte[] { 3 })).ToArray();
            var webp = System.Text.Encoding.ASCII.GetBytes("RIFF").Concat(BitConverter.GetBytes(body.Length)).Concat(body).ToArray();
            var cleanWebp = Purgia.Core.Analysis.DocumentMetadata.CleanWebp(webp)!;
            Check(F(pngm, "Author") == "Lukas" && cleanPng.Length == png.Length - 24 && !System.Text.Encoding.Latin1.GetString(cleanPng).Contains("Lukas") && System.Text.Encoding.Latin1.GetString(cleanPng).Contains("IDAT")
                  && (cleanWebp[20] & 0x0C) == 0 && BitConverter.ToInt32(cleanWebp, 4) == cleanWebp.Length - 8 && !System.Text.Encoding.ASCII.GetString(cleanWebp).Contains("EXIF")
                  && System.Text.Encoding.ASCII.GetString(cleanWebp).Contains("VP8 "),
                "metadata: PNG text chunks and WebP EXIF/XMP removed, picture data untouched");
        }
    }

    public static void Leftovers()
    {
        Console.WriteLine("Names outside the document properties:");
        const string secret = "jana.novakova";
        bool Holds(string file, string text)
        {
            using var z = System.IO.Compression.ZipFile.OpenRead(file);
            return z.Entries.Any(e => { using var r = new StreamReader(e.Open()); return r.ReadToEnd().Contains(text, StringComparison.Ordinal); });
        }
        string Part(string file, string name)
        {
            using var z = System.IO.Compression.ZipFile.OpenRead(file);
            using var r = new StreamReader(z.GetEntry(name)!.Open());
            return r.ReadToEnd();
        }
        string Field(string file, string name) => DocumentMetadata.Inspect(file)!.Fields.FirstOrDefault(f => f.Name == name)?.Value ?? "";

        var xlsx = P("path.xlsx");
        File.WriteAllBytes(xlsx, MakeZipWith(("xl/workbook.xml", "<workbook xmlns=\"m\" xmlns:mc=\"mc\"><fileSharing userName=\"" + secret + "\" readOnlyRecommended=\"1\"/><mc:AlternateContent><mc:Choice Requires=\"x15\"><x:absPath url=\"C:\\Users\\" + secret + "\\\" xmlns:x=\"x\"/></mc:Choice></mc:AlternateContent><sheets><sheet name=\"A\"/></sheets></workbook>")));
        bool seen = Field(xlsx, "Saved in").Contains(secret) && Field(xlsx, "Reserved by") == secret;
        DocumentMetadata.Clean(xlsx);
        var book = Part(xlsx, "xl/workbook.xml");
        Check(seen && !Holds(xlsx, secret) && !book.Contains("AlternateContent") && book.Contains("readOnlyRecommended") && book.Contains("<sheet name=\"A\"") && DocumentMetadata.Inspect(xlsx) is { HasPersonal: false },
            "Excel: the folder it was saved in and the name of who reserved it are removed, the sheets stay");

        const string template = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/attachedTemplate";
        var docx = P("template.docx");
        File.WriteAllBytes(docx, MakeZipWith(("word/_rels/settings.xml.rels", $"<Relationships xmlns=\"r\"><Relationship Id=\"rId1\" Type=\"{template}\" Target=\"file:///C:\\Users\\{secret}\\a.dotx\" TargetMode=\"External\"/></Relationships>")));
        seen = Field(docx, "Template path").Contains(secret);
        DocumentMetadata.Clean(docx);
        var links = Part(docx, "word/_rels/settings.xml.rels");
        Check(seen && !Holds(docx, secret) && links.Contains("Id=\"rId1\"") && links.Contains("Target=\"Normal.dotm\"") && !DocumentMetadata.Clean(docx).Changed,
            "Word: the path of the template is replaced and the link stays, once");

        var odt = P("initials.odt");
        File.WriteAllBytes(odt, MakeZipWith(("mimetype", "application/vnd.oasis.opendocument.text"),
            ("content.xml", "<o:d xmlns:o=\"o\" xmlns:m=\"m\"><o:annotation><m:creator-initials>JNxx</m:creator-initials></o:annotation></o:d>"),
            ("settings.xml", "<s xmlns:c=\"c\"><c:config-item c:name=\"PrinterName\">HP-Jana</c:config-item><c:config-item c:name=\"PrinterSetup\">SFAtSmFuYQ==</c:config-item><c:config-item c:name=\"ShowGrid\">true</c:config-item></s>")));
        seen = Field(odt, "Comment initials") == "JNxx" && Field(odt, "Printer") == "HP-Jana";
        DocumentMetadata.Clean(odt);
        Check(seen && !Holds(odt, "JNxx") && !Holds(odt, "HP-Jana") && !Holds(odt, "SFAtSmFuYQ") && Holds(odt, "ShowGrid\">true"), "OpenDocument: comment initials and the printer are removed, other settings stay");

        var pdf = P("rdf.pdf");
        const string rdf = "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><rdf:Description xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:creator><rdf:Seq><rdf:li>Jana Nova</rdf:li></rdf:Seq></dc:creator></rdf:Description></rdf:RDF>";
        File.WriteAllText(pdf, $"%PDF-1.4\n1 0 obj\n<</Type/Metadata/Subtype/XML>>stream\n{rdf}\nendstream\nendobj\n2 0 obj\n<</Type/Metadata/Subtype/XML>>stream\n<x:xmpmeta xmlns:x=\"adobe:ns:meta/\">{rdf}</x:xmpmeta>\nendstream\nendobj\n%%EOF");
        long length = new FileInfo(pdf).Length;
        seen = Field(pdf, "Author (XMP)") == "Jana Nova";
        DocumentMetadata.Clean(pdf);
        Check(seen && !File.ReadAllText(pdf).Contains("Jana") && new FileInfo(pdf).Length == length, "PDF: XMP without its wrapper is cleaned like the one with it");

        // a property set whose second part holds the custom fields: a text, a number and a date
        static byte[] I(int v) => BitConverter.GetBytes(v);
        var name1 = Cat(I(2), I(7), Ascii("Client\0")); var name2 = Cat(I(3), I(5), Ascii("Case\0")); var name3 = Cat(I(4), I(4), Ascii("Due\0"));
        var dictionary = Cat(I(3), name1, name2, name3); dictionary = Cat(dictionary, new byte[(4 - dictionary.Length % 4) % 4]);
        var parts = new (int Id, byte[] Data)[] { (0, dictionary), (1, Cat(I(2), I(1252))), (2, Cat(I(30), I(8), Ascii("MegaBnk\0"))), (3, Cat(I(3), I(4711))), (4, Cat(I(64), BitConverter.GetBytes(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc).ToFileTimeUtc()))) };
        var ids = new List<byte>(); var data = new List<byte>();
        foreach (var (id, d) in parts) { ids.AddRange(I(id)); ids.AddRange(I(8 + parts.Length * 8 + data.Count)); data.AddRange(d); }
        var first = Cat(I(8), I(0));
        var stream = Cat(new byte[] { 0xFE, 0xFF, 0, 0 }, new byte[20], I(2), new byte[16], I(68), new byte[16], I(76), first, I(8 + ids.Count + data.Count), I(parts.Length), ids.ToArray(), data.ToArray());
        var custom = OleMetadata.Properties(stream, custom: true);
        Check(OleMetadata.Properties(stream).Count == 0 && custom.Select(c => c.Id).SequenceEqual([0, 1, 2, 3, 4]) && custom.Select(c => c.Type).Skip(2).SequenceEqual([30u, 3u, 64u]), "Word 97-2003: the second set of properties is read");
        Check(OleMetadata.CustomFields(stream).Select(f => f.Name).SequenceEqual(["Custom: Client", "Custom: Case", "Custom: Due"]) && OleMetadata.CustomFields(stream)[0].Value == "MegaBnk"
              && OleMetadata.Blank(stream, []) && OleMetadata.CustomFields(stream).Count == 0 && !System.Text.Encoding.Latin1.GetString(stream).Contains("MegaBnk") && !OleMetadata.Blank(stream, []),
            "and its custom fields are listed with their names and blanked");
    }

    public static void Signed()
    {
        Console.WriteLine("Signed documents:");
        const string core = "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:creator>Jana</dc:creator></cp:coreProperties>";
        DocMeta? Office(string name, params (string, string)[] more)
        {
            File.WriteAllBytes(P(name), MakeZipWith(more.Prepend(("docProps/core.xml", core)).ToArray()));
            return DocumentMetadata.Inspect(P(name));
        }
        var plain = Office("plain.docx", ("word/document.xml", "<w/>"));
        var signed = Office("signed.docx", ("word/document.xml", "<w/>"), ("_xmlsignatures/sig1.xml", "<Signature/>"));
        Check(plain is { Signed: false } && signed is { Signed: true, HasPersonal: true } && signed.Warnings.Any(w => w.StartsWith("Digitally signed", StringComparison.Ordinal)),
            "a signed Word file is recognized and warns");

        File.WriteAllBytes(P("signed.pdf"), Ascii("%PDF-1.4\n1 0 obj\n<</Author(Jana)>>\nendobj\n2 0 obj\n<</Type/Sig/ByteRange [0 10 20 30]/Contents<00>>>\nendobj\ntrailer\n<</Info 1 0 R>>\n%%EOF\n"));
        File.WriteAllBytes(P("unsigned.pdf"), Ascii("%PDF-1.4\n1 0 obj\n<</Author(Jana)>>\nendobj\ntrailer\n<</Info 1 0 R>>\n%%EOF\n"));
        Check(DocumentMetadata.Inspect(P("signed.pdf")) is { Signed: true } && DocumentMetadata.Inspect(P("unsigned.pdf")) is { Signed: false }, "a signed PDF is recognized");
    }
}
