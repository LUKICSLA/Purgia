namespace Purgia.Wpf.Help;

internal static partial class HelpContent
{
    private static HelpTopic[] FilesTopics =>
    [
        new("analyzer", "Disk analyzer", "\uEB05", """
# Disk analyzer

Shows exactly what takes up space.

1. Click **Analyze** for a drive or **Choose folder…**.
2. Browse the **folder tree** sorted by size. Select an item to **Open** it in Explorer or **Delete** it (to the Recycle Bin by default).

## Views

- **Usage map** – a treemap: every rectangle is a file or folder, the bigger the rectangle, the more space it takes.
- **Changes** – what grew or shrank since the last analysis of the same folder (Purgia keeps a snapshot).
- **File types** – space by extension.

## Fast scan

When Purgia runs [as administrator](topic:admin) and the drive uses NTFS, it reads the **file table of the drive** at once instead of going through every folder. That is much faster on drives with many files, and it also shows folders you normally can't open and Store apps. The result line then says **fast scan**.

It is used for whole drives and folders near the top, such as `C:\Users\you`; a small folder is quicker to read directly. If anything about the table is unusual, Purgia reads folder by folder as before. It is used wherever Purgia searches a whole drive:

- Disk analyzer, Large files, Duplicates and similar photos, [Free up space](topic:freespace)
- [Empty folders](topic:emptyfolders), [Projects](topic:projects), [Metadata privacy](topic:photoprivacy) and the deep scan in [Cleanup](topic:cleaner)
- [Defragmentation](topic:defrag) – it no longer opens every file to count its fragments

Everything found is checked again before it is offered or changed. Turn it off in Settings › Disk scanning.

> [!NOTE]
> A fast scan sees more than a normal one, so changes are compared only with the previous scan of the same kind.

> [!TIP]
> Tiny files are merged into one item to keep the tree fast even with millions of files – set the limit in Settings › Tools. You can also start the analyzer from Explorer with **Analyze with Purgia** (Settings › Explorer).
"""),

        new("largefiles", "Large files", "\uE721", """
# Large files

The largest files in a folder or on a whole drive – forgotten ISOs, videos, installers and backups.

1. Choose the folder (**…**), set **min. MB** and **max. count**, and click **Search**.
2. Double-click a file to open its location in Explorer.
3. Check the files you don't need and delete them (to the Recycle Bin), or use **Secure delete** to overwrite them. A file with another name on the drive (hard link) loses only this name; Purgia tells you when the content stays.

**Export CSV** saves the list.
"""),

        new("duplicates", "Duplicates", "\uE8C8", """
# Duplicates

Finds identical files and helps you keep just one copy.

## How duplicates are found

Files of the same size are compared by a fingerprint of their start and end, and the candidates by the **SHA-256 of the whole content** – so only truly identical files are reported, whatever their names.

1. Choose the folder (**…**), set **min. KB** and click **Search**.
2. Use **Keep oldest**, **Keep newest** or **Keep largest** to select copies automatically, or check them yourself.
3. Delete the checked copies (to the Recycle Bin). Purgia never lets you delete **all** copies of a file.

## Similar photos

This mode uses a perceptual fingerprint to find resized, re-saved or slightly edited copies and burst shots, with thumbnails to compare.

## Replace with hard links

Frees the space of duplicates **without deleting anything**: each copy becomes a hard link to one file, so every path keeps working. Works on NTFS; files are compared byte for byte before linking, and any change is rolled back on an error. Files that are already linked are not reported as duplicates.

> [!WARNING]
> Hard-linked copies share their content – editing one changes all of them. Use it for files you only read (photos, music, installers), not for documents you edit.
"""),

        new("downloadstidy", "Downloads tidy", "\uE896", """
# Downloads tidy

Finds downloads you no longer need:

- **Installers of programs that are already installed** – the product name from the file is matched against installed apps. An installer that is **newer** than what you have installed is kept.
- **Archives already extracted** next to them – every file of the archive is present with the same size.
- Files **downloaded twice** – "report (1).pdf" identical to "report.pdf".
- **Unfinished downloads**.

1. Choose the folder (Downloads by default) and click **Search**.
2. **Why** tells you the reason for each file and **Details** shows more. Uncheck what you want to keep.
3. Delete the checked files (to the Recycle Bin).

**Export CSV** saves the list.
"""),

        new("compression", "Compression", "\uE7B8", """
# Compression

Frees space **without deleting anything**, using the compression built into Windows (NTFS). Compressed files open normally – programs don't notice any difference.

## Compress a folder

1. Choose a folder – games and programs compress best.
2. Pick the **Method**: XPRESS 4K (fastest) to XPRESS 16K, or LZX (smallest, best for files that are read but rarely written).
3. **Estimate** shows the expected saving from samples of every file. Formats that are already compressed (videos, archives, JPEGs) are skipped.
4. **Compress**. **Uncompress** returns the folder to its original state any time.

## Compact OS

**Compact OS** compresses the Windows system files – typically 2 to 4 GB saved. It can be turned off again.

> [!NOTE]
> On a slow hard drive compression can even speed reading up; on a fast SSD the CPU does a little more work. Don't compress folders that change all the time (databases, virtual machines).
"""),

        new("installercache", "Installer leftovers", "\uE7C3", """
# Installer leftovers

Windows keeps a copy of every installed **.msi** package and every update (**.msp**) in the hidden folder `C:\Windows\Installer`, so a program can be repaired or uninstalled later. When a program is uninstalled or an update is replaced by a newer one, its copy sometimes stays behind. Over the years these orphaned files often take several GB.

1. Click **Scan**.
2. Look through the list – the product and publisher tell you what each file was for.
3. Click **Move to backup** and choose another drive. If nothing asks for the files for a few weeks, delete the backup.

## How Purgia decides what is orphaned

1. It asks the Windows Installer which programs and updates are installed - for **all users** - and which file in the folder belongs to each of them.
2. It reads the same information from the registry as a second source.
3. A file is listed only when **neither** of them refers to it. Files from the last two days are left out (an installation may not be finished), and so are subfolders and anything that is not .msi / .msp.

If the list of installed programs can't be read, the scan stops with an error instead of guessing. Needs [administrator rights](topic:admin).

## What you can do

- **Move to backup** (recommended) - moves the ticked files into a dated *Purgia Installer backup* folder with a list of what was moved. Choose another drive or a USB disk - a folder on the same drive frees no space there.
- **Restore from backup** - pick a *Purgia Installer backup* folder and the files go back to `C:\Windows\Installer` (nothing there is overwritten). Purgia remembers the content of every file it moved away and asks before it restores one it does not recognize, for example from a backup made by an older version.
- **Delete permanently** - asks twice and can't be undone.

The Product and Publisher columns come from the file itself, so you can see what each file was for.

> [!WARNING]
> Files from **Adobe** products are left unticked: Adobe Acrobat and Reader are known to need patch files Windows does not list. Keep the backup for a while - if a program ever asks for its installation source during a repair or uninstall, restore the backup.

> [!NOTE]
> Nothing is done while another installation or uninstallation is running.
"""),

        new("cloudfiles", "Cloud files", "\uE753", """
# Cloud files

OneDrive, Dropbox, iCloud and other cloud apps that use Windows' *Files On-Demand* keep every file you have opened or synced on your drive as well. **Free up space** makes such files **online-only**: the local copy is removed, but the file stays in the cloud and in Explorer and downloads again as soon as you open it. Nothing is deleted.

## How to use it

1. Choose which files to consider - by default those **not changed for 30 days**, because recently changed files are probably still in use.
2. Click **Scan**. Purgia finds your cloud folders and lists, for every top-level folder, how much of it is stored on this PC. Only attributes are read - nothing is downloaded. Double-click a row to open the folder.
3. Tick the folders and click **Free up space**.

The cloud app removes the local copies in the background, usually within a few minutes. Scan again afterwards to see the result.

## Always keep on this device

Files you set to *Always keep on this device* in Explorer are shown in their own column and are left alone. Tick **Also files set to "Always keep on this device"** to switch them to online-only too.

> [!NOTE]
> Online-only files can't be opened without an internet connection. Free up space in folders you need on the go (for example on a laptop before a trip) only after you are back online.

> [!TIP]
> This is the same as **Free up space** in the right-click menu of Explorer, done for many folders at once and with the sizes shown first.
"""),

        new("foldermover", "Move to another drive", "\uE8DE", """
# Move to another drive

Moves a big folder – a game, a program, an old project – to another local drive and leaves a **junction** at the old place, so programs and shortcuts keep working as if nothing happened.

1. Choose the **Folder** and where to **Move to**.
2. **Check** verifies free space and whether the folder is in use.
3. **Move**. The copy is verified before the original is removed; if anything is in use or changed during the copy, nothing changes.

The **Moved folders** list shows the original place (now a link) and where the data is stored. **Move back** returns a folder any time.

**Programs** from Program Files go to the folder *Moved by Purgia (programs)*, which only administrators can change – the same protection they had before. Programs moved by an older version lie in *Moved by Purgia*, which every program on the PC can change: move them back and move them again.

If the power goes out during a move, the next start of Purgia puts the folder back to its place and tells you which unfinished copy you can delete.

> [!TIP]
> Close the program or game before moving its folder.
"""),

        new("photoprivacy", "Metadata privacy", "\uE707", """
# Metadata privacy

Photos and documents carry hidden data – where a photo was taken, who wrote a document, who commented on it. This page finds it and removes it before you share files.

## Photo location

1. Choose a folder and click **Search** (**Only photos with location** shows just those that reveal a place).
2. Each JPEG shows its location, camera and date; **Show on map** opens the place.
3. **Remove location** clears just the GPS data; **Remove all metadata** drops Exif, XMP, IPTC and comments but keeps the orientation and color profile. It also drops what some phones attach behind the photo (HDR data, depth, the video of a motion photo), because these parts carry their own metadata.

The picture is never re-encoded, so its quality stays exactly the same.

## Documents and pictures

Checks **PDF, Word, Excel, PowerPoint (also 97-2003), OpenDocument, Visio, Outlook messages, PNG and WebP** for author, last saved by, company, manager, **comment and tracked-change authors**, custom fields, the folder or template path saved inside, embedded previews and the software used. PDFs are also checked for hidden JavaScript, attached files and earlier saved versions. When a PDF has metadata Purgia cannot read or clean, it says so.

Select a file to see its metadata – red means it names a person, a company or a place. **Remove personal metadata** cleans the file without touching the text, tables, pictures or formatting and keeps the file date. **Digitally signed** files are not checked for you: any change makes the signature invalid.
"""),

        new("emptyfolders", "Empty folders", "\uE8B7", """
# Empty folders

Finds folders without files, including whole trees of nested empty folders.

1. Choose a folder (**…**) and click **Search**. System areas are skipped.
2. Uncheck the folders you want to keep.
3. Delete the checked ones. Each folder is verified again right before that.

**Export CSV** saves the list.

A folder that contains only `desktop.ini` or `Thumbs.db` can be treated as empty (Settings › Tools).
"""),

        new("projects", "Projects", "\uE943", """
# Projects

Build outputs and caches of software projects – they are created again by the next build:

- .NET `bin`/`obj` and `.vs`, `node_modules`, Rust `target`, Gradle build, Python cache
- Unity `Library`/`Temp`/`obj`/`Logs`, Godot `.godot`, Unreal `Intermediate` and DDC

A folder is reported **only when a project file sits next to it**, so a random folder called "bin" is left alone.

1. Choose the folder with your projects and click **Search**.
2. **Check unused** selects projects **unchanged ≥ N days**, so projects you work on now stay intact.
3. Delete the checked folders. The next build creates them again.

**Export CSV** saves the list.
"""),
    ];
}
