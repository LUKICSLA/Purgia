namespace Purgia.Wpf.Help;

internal static partial class HelpContent
{
    private static HelpTopic[] RecoveryTopics =>
    [
        new("recovery", "File recovery", "\uE777", """
# File recovery

Brings back deleted files from hard drives, SSDs, USB sticks and memory cards – **NTFS, FAT12/16/32 and exFAT**, and **RAW** drives whose file system is damaged.

> [!IMPORTANT]
> Act quickly and **don't write anything to the drive** the files were on – every new file can overwrite them. Recover to a **different drive**.

## How to recover

1. Choose the drive and click **Search for deleted files**. This reads the file system and finds deleted files with their names and folders in seconds to minutes.
2. If the files are not there (formatted drive, long ago), run **Deep scan**. It searches the free space for files by their content (file carving) and reassembles fragmented files. It takes longer and the names are lost, but it finds photos, documents, videos, archives, camera RAW files and much more. If you cancel it or the drive disconnects, the files found until then stay in the list.
3. Use the filters, **Search content** (keeps only files containing a text) and **Preview** to find what you need.
4. **Check integrity** shows which files will open correctly. **Chance** estimates how well a file can be recovered.
5. **Recover selected…** to a folder on another drive. **Keep folder structure** keeps the original folders; modification times are kept. Places a failing disk cannot read are filled with zeros, and Purgia says how many files are incomplete.

**Repair damaged** fixes a cut-off JPEG, re-encodes a cut-off PNG and rebuilds a DOCX/XLSX/PPTX/ODT/ZIP from its intact parts – the repaired copy is saved next to the recovered file.

## More tools

- **Lost partitions…** – finds deleted or lost partitions on the disks (even after the partition table was wiped) and scans them like a drive. Save what you find to **another disk**; Purgia warns you when the folder is on the same one.
- **Disk image…** / **Save drive image…** – for a failing disk: first everything readable is copied while bad areas are skipped, then the skipped areas sector by sector. If the disk disconnects, Purgia stops asking it and keeps what it has copied. Then recover from the image instead of the dying disk.
- **Save scan…** / **Open scan…** – reopen a long deep scan later without scanning again.
- **Thumbnail cache…** – saves the previews Windows keeps of viewed photos and videos, often the only trace of photos deleted long ago.
- **Secure overwrite…** – the opposite: makes deleted files unrecoverable.

## Good to know

- Files from an **emptied Recycle Bin** get their original names and folders back.
- **SSDs** erase deleted data in the background (TRIM). Files that the SSD already erased are marked, so you don't recover empty files. On SSDs, recovery succeeds mainly right after deleting.
- Also try [Previous versions](topic:previousversions) and [Unsaved work](topic:unsavedwork) – they can bring files back that recovery can't.

File recovery needs [administrator rights](topic:admin).
"""),

        new("previousversions", "Previous versions", "\uE81C", """
# Previous versions

Restores deleted and overwritten files from **Windows restore points (shadow copies)**. They come back even when the space on the disk was already reused and [File recovery](topic:recovery) can't help.

1. Choose a folder and click **Search**. Purgia looks through every shadow copy of the drive.
2. **Include older versions of existing files** also lists earlier versions of files that still exist.
3. **Restore to original place** (never overwrites – older versions get a dated name) or **Restore to…** another folder. Modification times are kept.

> [!NOTE]
> This works only when System Protection is on for the drive. **System Protection…** opens the Windows settings where you can turn it on for the future.
"""),

        new("deletionhistory", "Deletion history", "\uE74D", """
# Deletion history

What was deleted, from which folder and when – read from the **NTFS change journal** that Windows keeps.

1. Choose the drive and click **Load history**.
2. Find your file with the filter. **Hide system, temporary and app data files** keeps the list readable.
3. **Find in File recovery** opens [File recovery](topic:recovery) filtered to the file's name.

You see files deleted directly, moved to the Recycle Bin and emptied from it (with the original name and folder), even after their records on the disk were reused.
"""),

        new("unsavedwork", "Unsaved work", "\uE74E", """
# Unsaved work

Documents lost in a crash or closed without saving – recovered from the automatic backups applications keep:

- Word, Excel and PowerPoint **AutoRecover** and never-saved Office files
- **Windows 11 Notepad tabs** (the text is extracted)
- Notepad++, VS Code and Cursor, LibreOffice, Photoshop and Visual Studio

1. Look through the list; **Search again** refreshes it.
2. Use **Open a copy** to see what is inside.
3. **Save copies to…** keeps the checked ones.

The backups themselves are never touched, so the application can still restore them itself.

> [!TIP]
> Word opens `.asd` files via *File › Open*; Excel AutoRecover files open directly.
"""),
    ];
}
