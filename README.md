<p align="center"><img src="src/Purgia.Wpf/Assets/purgia.png" width="96" alt="Purgia"></p>

# Purgia

[![Build & test](https://github.com/LUKICSLA/Purgia/actions/workflows/ci.yml/badge.svg)](https://github.com/LUKICSLA/Purgia/actions/workflows/ci.yml)
[![VirusTotal check](https://github.com/LUKICSLA/Purgia/actions/workflows/virustotal.yml/badge.svg)](https://github.com/LUKICSLA/Purgia/actions/workflows/virustotal.yml)
[![Latest release](https://img.shields.io/github/v/release/LUKICSLA/Purgia)](https://github.com/LUKICSLA/Purgia/releases/latest)
[![Stable downloads](https://img.shields.io/endpoint?url=https%3A%2F%2Flukicsla.github.io%2FPurgia%2Fdownloads-stable.json)](https://github.com/LUKICSLA/Purgia/releases/latest)
[![Nightly downloads](https://img.shields.io/endpoint?url=https%3A%2F%2Flukicsla.github.io%2FPurgia%2Fdownloads-nightly.json)](https://github.com/LUKICSLA/Purgia/releases)
[![License: GPL v3](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

Disk cleanup, analysis, file recovery, defragmentation, complete uninstall, secure erase, metadata removal and performance tools for Windows 10/11 in one free tool.
Website: [lukicsla.github.io/Purgia](https://lukicsla.github.io/Purgia/)
C# / WPF / .NET 10, no NuGet packages except Velopack.

Purgia does not send any data anywhere. The only network requests are an optional check for new versions on GitHub,
which you can turn off in Settings, and - only when you click Check on the Drivers page - Windows Update and NVIDIA's driver lookup
(no hardware details are sent).

## Features

| Page | Description |
|---|---|
| **Overview** | **Recommended for this PC**: up to three steps worth taking right now, each with the reason and a button to the right page - from free space and its trend, cache, Recycle Bin, Windows.old, Downloads, startup programs, disk state and outdated programs. **Learns locally** which caches fill up again within days and stops recommending them; steps you put off return later, serious problems always stay. **Health score** 0-100 from the same check, and **all results** on demand: what the score is made of and how much cache, Recycle Bin, hiberfil.sys, Windows.old and Downloads take up. Drives with usage. **Disk-full forecast**: daily free space samples show how fast each drive fills up and roughly when it will be full. |
| **Live log** | In the bottom panel (3 - 15 lines, shown only during and after an operation): scanned folders, found and deleted files, skipped (in-use) files, tool steps and results. Operations with a known amount of work also show the **estimated time left** next to the progress bar. |
| **Cleanup** | 63 categories in 6 groups: Windows (Temp, Microsoft Store app caches, Windows Update, Delivery Optimization, WER, memory dumps, logs, DirectX cache, Recycle Bin…), browsers (Chrome, Edge, Brave, Vivaldi, Opera/GX, Firefox - all profiles), apps (new and classic Teams, Discord, Slack, VS Code, Cursor, Spotify, Steam, Epic Games Launcher, Zoom, Adobe media cache, OneDrive), graphics (NVIDIA/AMD/Intel shader caches, extracted driver installers), **development** (NuGet, VS ComponentModelCache, npm/Yarn/pnpm, pip, Go, Gradle, Maven, Cargo, JetBrains, Playwright, Electron, Unity) and **privacy** (history, sessions and cookies - off by default). **Custom cleanup rules**: your own folders with file masks, subfolders and minimum age, each shown as a category. **Deep scan** searches the whole PC for what the categories don't know: Chromium/Electron/WebView2 caches of any app (recognized by their file layout, not just a folder name), forgotten temporary files, unfinished downloads, Office lock files, Thumbs.db, memory dumps and CHKDSK fragments on all drives - system folders, `.git`/`node_modules`, cloud placeholders and exclusions are skipped, and only exactly the files found can be deleted. Only categories that exist on the PC are shown; before cleaning you see the size, file count and largest files. Running apps that lock files can be closed politely (like clicking X) before cleaning, and after cleaning Purgia names the programs that still held skipped files open. |
| **Free up space** | Say how many GB you need on a drive and Purgia puts together **the least risky steps that are enough**: cache first, then the Recycle Bin, finished downloads, build output of old projects and cloud files that can stay in the cloud, and only then things you have to decide about (Windows.old, hibernation, large files unchanged for half a year). Caches that come back within days go last among the safe ones. The result is **measured on the drive**, not added up from estimates. |
| **Registry** | 9 checks: orphaned uninstall entries, Run/RunOnce pointing to missing programs, App Paths, MUICache, compatibility entries, SharedDLLs, help files, Windows Installer folders and privacy (Win+R, address bar, recent documents and dialogs). An entry is reported only if it can be **proven** that the target does not exist on a connected local drive. Automatic **.reg backup** before every fix, one-click restore. |
| **Activity** | What Purgia did day by day: files deleted, space freed, cleanups, files checked, registry entries fixed, programs uninstalled, files recovered or erased and apps put to sleep, each with a chart for 7, 30 or 90 days or 12 months. Numbers only, stored on this PC. |
| **Startup** | Programs started after sign-in with publisher; enable/disable like Task Manager (StartupApproved) - nothing is deleted. **Scheduled tasks** tab for sign-in/boot tasks. **Boot time** tab: duration of recent boots and the programs, drivers and services that Windows itself measured as slowing the boot down (Diagnostics-Performance log). |
| **Performance** | **Puts background apps to sleep**: everything an app starts by itself (startup entries, scheduled tasks, auto-start services) is grouped per app with its running processes and memory use. Sleep switches it all off (services only start when needed, nothing is uninstalled), optionally closes the app now; **Wake up** restores every item exactly as it was (delayed services included). Apps that switch their items back on after an update are put to sleep again by the monitor. Security software and hardware helpers stay awake. |
| **Memory** | **RAM, page file and VRAM monitor with safe memory cleaning**: used and free RAM, commit charge, dedicated video memory, standby cache, a two-minute graph and a memory pressure indicator (OK / high / critical). Cleaning trims the working sets of inactive applications (mark and sweep) - nothing is deleted, the data is loaded back on demand. Applications are grouped by category for review; Purgia itself, system, critical (blue-screen risk) and service processes, the active window and busy, allocating or debugged processes are always protected. Every cleaning runs safety checks (cooldown, commit headroom, overflow risk) and asks twice; each trim runs under a watchdog. As administrator also flushes the modified list and purges the low-priority standby list, and **deep cleaning** empties the working sets of all processes, purges the whole standby list, drops the system file cache, combines identical memory pages and flushes the registry cache. The process list flags possible **memory leaks**, stuck applications and handle overflows and can trim or end a single process. A report shows what was freed per process. |
| **Updates** | Outdated programs via winget (PowerShell module Microsoft.WinGet.Client or winget text output) and silent bulk updates. |
| **Drivers** | Newer drivers **from Windows Update** - signed by Microsoft and offered for exactly this hardware, no third-party driver databases. Installs the selected ones with a restore point created first and asks for a restart when needed. **From manufacturer**: graphics drivers often reach the manufacturer's site months earlier - NVIDIA cards are checked through NVIDIA's official driver lookup (no hardware details are sent), the installer is downloaded only from NVIDIA's download server over https and started only with a valid NVIDIA signature (notebook package for laptop GPUs); AMD and Intel have no public lookup, so their official detection pages are offered. **Old drivers**: the Driver Store keeps every driver version ever installed (a graphics driver is often 1 GB or more) - Purgia lists older versions of drivers that have a newer version installed (pre-selected), drivers of devices that are no longer connected and drivers no device uses (both unchecked). Removal uses pnputil without force, so Windows itself refuses a driver that a connected device uses; restore point and an optional backup export first, drivers needed to start Windows are marked. Overview of installed drivers with their date and age, unsigned and very old drivers are marked. |
| **Applications** | Installed programs with size, date and publisher, search. **Complete uninstall**: after the program's own uninstaller has finished (Purgia waits also for uninstallers that restart themselves from Temp), its **leftovers** are found - folders, shortcuts, registry keys, startup entries, services and scheduled tasks. Items that surely belong to the program are selected, items only named like it are offered unselected; folders that hold another installed program are never offered. Files go to the Recycle Bin, the registry is backed up first. **Several programs at once**, optionally **silent** (quiet uninstall or MSI). **Force removal** of programs whose uninstaller is missing or broken. **Install with tracking**: the state of program folders, shortcuts, registry, services and tasks is recorded before and after an installation, so everything it added can be removed later - also programs without an uninstall entry. **Restore point** before every uninstall (optional). **Old leftovers**: folders no installed program uses (program folders without programs, data folders unused for half a year), settings that point only to deleted folders and broken shortcuts of programs uninstalled long ago. **Uninstall with Purgia** in the context menu of programs and shortcuts (Settings). **Browser extensions** of Chrome, Edge, Brave, Vivaldi, Opera and Firefox with their state, store origin and access to all websites; opens an extension's page in its browser, Firefox add-ons can be removed directly. **Fast or deep scan** for leftovers: the deep scan also looks one folder level deeper, in Temp and Documents, and searches the whole registry for anything that points to the program's folders - COM classes, type libraries, file types and Open with entries, shared file and Windows Installer records, compatibility settings, firewall rules and component uninstall entries. |
| **File recovery** | **NTFS, FAT12/16/32 and exFAT** (disks, USB sticks, SD cards) and **RAW** drives with a damaged file system. NTFS: reads the MFT directly, rebuilds paths, reassembles large fragmented files whose runs continue in extension records (**$ATTRIBUTE_LIST**). FAT/exFAT: deleted entries with long names, also inside **deleted folders**; Windows clears the high word of the first cluster on FAT32 - every candidate is tried and the one whose content matches the file type wins. **Smart layout reconstruction**: when the cluster chain is gone, candidate layouts (intact exFAT chain, contiguous, the next free clusters around existing files) are verified by the file's internal structure and the valid one is used. **Deep scan** (file carving) of free space - reads a candidate as a stream of free clusters, so **fragmented files are reassembled**; formats are parsed for their exact length (PNG chunk CRCs, JPEG markers, ZIP central directory, OLE FAT, MP4 boxes, Matroska, RIFF, 7z, RAR4/RAR5 header CRCs, MP3 frames, SQLite pages, Photoshop RLE tables, TIFF IFDs…) - including **camera RAW photos** (CR2, NEF, ARW, DNG, PEF). **Integrity check** shows which files will open correctly before recovering. **Repair of damaged files**: a cut-off JPEG gets a proper end, a cut-off PNG is re-encoded from its surviving rows and a DOCX/XLSX/PPTX/ODT/ZIP without its central directory is rebuilt from the intact parts - the repaired copy is saved next to the recovered file. **Preview** (image / text / hex), **secure overwrite** of deleted files on NTFS, FAT32 and exFAT so nobody can recover them (FSCTL_MOVE_FILE onto the free clusters), **drive image** for failing disks (first everything readable while bad areas are skipped quickly, then the skipped areas sector by sector with retries; unreadable sectors are listed in a .badsectors.txt map) and recovery from images, **saved scans** (reopen a long deep scan later without scanning again), date and type filters, CSV export. Recovery keeps folders and modification times; recovering to the same drive is possible after a warning (the selection is buffered in memory first). **Lost partitions**: finds deleted or lost NTFS, FAT and exFAT partitions on the physical disks or inside an image by their boot sectors (also the NTFS backup boot sector) - even after the partition table was wiped or re-created - and scans them like a drive. **Emptied Recycle Bin**: files left as $Rxxxxxx get their original names and folders back from the matching $I files (also whole recycled folders). **Content search**: keeps only deleted files that contain a text - plain text in any encoding, Word/Excel/PowerPoint/OpenDocument and compressed PDF text. **SSD awareness**: files the SSD already erased (TRIM, content all zeros) are marked as such, so you do not recover empty files. **Thumbnail cache**: saves the previews Windows keeps of viewed photos and videos, often the only trace of photos deleted long ago. Verified by integration tests on real NTFS, FAT32 and exFAT images (byte-for-byte SHA-256 match), including lost partitions on a disk without a partition table. |
| **Previous versions** | Deleted and overwritten files from **Windows restore points (shadow copies)** - they come back even when the disk space was already reused and carving cannot help. Searches every shadow copy of the drive, shows deleted files and optionally older versions of changed files, restores to the original place (never overwrites - older versions get a dated name) or to another folder, keeps modification times. |
| **Deletion history** | What was deleted, from which folder and when - read from the **NTFS change journal**. Shows files deleted directly, moved to the Recycle Bin and emptied from it (with the original name and folder), even after the MFT records were reused. Hides system and app data churn, one click opens File recovery filtered to the name. |
| **Unsaved work** | Documents lost in a crash or closed without saving, from the automatic backups applications keep: Word, Excel and PowerPoint AutoRecover, never-saved Office files, **Windows 11 Notepad tabs** (the text is extracted), Notepad++, VS Code and Cursor, LibreOffice, Photoshop and Visual Studio. Copies are saved or opened - the backups themselves are never touched. |
| **Defragmentation** | Works on **NTFS, FAT32 and exFAT** (also external drives - the Windows optimizer does not support exFAT at all). Disk map (usage + fragmented files in red), most fragmented files, **folder defragmentation**, defragmentation of selected files via FSCTL_MOVE_FILE (the same API as the built-in defrag). **Whole-drive defragmentation**: quick (files with 5+ fragments up to 1 GB) or full with **free space consolidation** - files are packed towards the start of the drive so free space forms one large block (files over 1 GB stay in place, the MFT zone is avoided), optionally with **large files moved to the end of the drive** so the fast start of a hard drive stays for files used often. **Scheduled defragmentation**: weekly run of hard drives only while the PC is idle, SSDs are skipped (Purgia installed in Program Files does it itself; other copies schedule the optimizer of Windows, because a program in a user folder must not run with administrator rights). SSD detection, whole-drive optimization (TRIM). |
| **Disk health** | SSD/HDD state according to Windows (Get-PhysicalDisk): health, temperature, power-on hours, errors; **wear and data written read from the drive itself** (NVMe health log, ATA device statistics, SMART). **Warns when a drive gets worse**: daily history of bad, pending and unrepaired sectors, spare cells, cable errors, overheating and power cuts, writes a day and rated life left, slower SATA/PCIe connection than the drive supports, the short self-test of the drive. **Speed test**: uncached sequential read/write and random 4 KB reads with a verdict (HDD / SATA SSD / NVMe / slow USB). |
| **Surface test** | **Read-only sector scan of a whole physical disk**, one partition or unallocated space - works below the file systems, so it covers **every file system**: NTFS, FAT12/16/32, exFAT, ReFS, ext2/3/4, Btrfs, XFS, F2FS, JFS, ReiserFS, Linux swap, APFS, HFS+, ISO 9660/UDF and encrypted containers (BitLocker, LUKS, LVM, Linux RAID), all recognized by their signatures. **Read** mode (uncached, every sector) or **Verify** mode (IOCTL_DISK_VERIFY - the drive checks sectors itself). Live map colored by response time (< 5 / 20 / 50 / 150 / 500 ms, ≥ 500 ms, unreadable) with counts and a speed graph along the disk. Unreadable blocks are **pinpointed** to single sectors (with a budget to spare a failing drive); the scan stops after many errors in a row. **Affected files**: NTFS via FSCTL_LOOKUP_STREAM_FROM_CLUSTER, FAT/exFAT/ReFS via file extents; free space, page file, file system structures and the partition table are told apart; Linux/Mac partitions get the block number and the command to find the file (e.g. `debugfs icheck`). CSV export. **File system check / repair** with chkdsk (read-only or /r, scheduled at restart for the Windows drive). |
| **Disk analyzer** | **Fast scan**: as administrator the file table (MFT) of an NTFS drive is read at once instead of folder by folder, with a fallback to the normal way - used by every search of a whole drive (Large files, Duplicates, similar photos, Free up space, Empty folders, Projects, Metadata privacy, the deep scan) and by Defragmentation, which no longer opens every file to count its fragments. Folder tree sorted by size, **squarified treemap**, **changes since the last analysis**, statistics by extension, deleting directly from the tree. |
| **Large files** | Top N largest files above a limit. |
| **Duplicates** | Size → fingerprint of start and end → SHA-256 of the whole content. **Similar photos** mode: perceptual fingerprint (dHash) finds resized, re-saved or edited copies and burst shots, with thumbnails. Automatic “keep oldest/newest/largest” selection, protection against deleting all copies. **Replace with hard links**: frees the space of duplicates without deleting anything - each copy becomes a hard link to one file, so every path keeps working (NTFS, byte-for-byte check before linking, changes are rolled back on any error); already linked files are not reported as duplicates. |
| **Downloads tidy** | Downloads you no longer need: **installers of programs that are already installed** (product name from the file version info matched against installed apps; an installer newer than the installed program is kept), **archives already extracted** next to them (every file present with the same size), files **downloaded twice** (“report (1).pdf” identical to “report.pdf”) and unfinished downloads. |
| **Compression** | Frees space without deleting anything: Windows transparent compression (XPRESS 4K/8K/16K or LZX) of folders with games and programs - files open normally. Estimates the saving first from samples of every file, skips formats that are already compressed, can uncompress again. **Compact OS** on/off for the Windows system files (about 2-4 GB). |
| **Installer leftovers** | **Orphaned .msi / .msp files in `C:\Windows\Installer`** - copies of programs and updates that are gone, often several GB. A file is listed only when neither the Windows Installer API (installed products and patches of all users) nor the registry refers to it; files from the last two days and subfolders are never touched, and the scan stops instead of guessing when the installed products can't be read. Product and publisher are read from each file; Adobe files stay unticked. **Move to backup** (dated folder with a manifest; **Restore from backup** puts the files back and asks before restoring a file whose content Purgia does not recognize) or delete permanently after a double confirmation. Needs administrator rights. |
| **Cloud files** | **Frees space taken by downloaded cloud files** - OneDrive, Dropbox, iCloud and any other app using the Windows cloud files API (sync roots are read from the Windows registry). Lists per top-level folder how much is stored locally (only attributes are read, nothing is downloaded), by default only files not changed for 30 days. **Free up space** switches the ticked folders to online-only, like Explorer's *Free up space*: nothing is deleted, the files stay in the cloud and download again when opened. Files set to *Always keep on this device* are left alone unless you include them. |
| **Move to another drive** | A big folder (a game, a program, an old project) moves to another local drive and a **junction** stays at the old path, so programs and shortcuts keep working. The copy is checked before the original is removed, nothing changes if the folder is in use, programs go to a folder only administrators can change, a move interrupted by a power cut is put right at the next start, and **Move back** returns it any time. |
| **Metadata privacy** | **Photo location**: JPEG photos that reveal **where they were taken (GPS)** - with camera and date, a map link and thumbnails. **Remove location** clears the GPS data in place, also in pictures and videos attached behind the photo (motion photos); **remove all metadata** drops Exif, XMP, IPTC, comments and these attached parts while keeping orientation and the color profile. The picture is never re-encoded, so the quality stays exactly the same. **Documents and pictures**: hidden data in **PDF, Word, Excel, PowerPoint (also 97-2003), OpenDocument, Visio, Outlook messages, PNG and WebP** - author, last saved by, company, manager, **comment and tracked-change authors**, custom fields, embedded previews, XMP and the software used; PDFs are also checked for hidden JavaScript, attached files and earlier saved versions. **Remove personal metadata** cleans the file without touching the text, tables, pictures or formatting and keeps the file date; PDFs are cleaned in place at the same length, so the file structure stays valid (also PDF/A). |
| **Empty folders** | Recursive (including nested empty trees), optionally ignores desktop.ini/Thumbs.db, every folder is verified again before deletion. |
| **Projects** | bin/obj, .vs, node_modules, target, Gradle build, Python cache, **Unity Library/Temp/obj/Logs, Godot .godot, Unreal Intermediate/DDC** - only when a project file sits next to it. “Unchanged ≥ N days” filter. |
| **Secure erase** | Data destroyed for good: **files and folders** (also their alternate data streams and the slack of the last cluster, names scrambled by renaming, compressed files decompressed first), the **free space** of a drive (files deleted earlier can no longer be recovered), a whole **partition** or a whole **disk** (all partitions removed, every sector overwritten, optionally made usable again). Standards: NIST SP 800-88 Clear, pseudorandom data, British HMG IS5, Russian GOST R 50739-95, US DoD 5220.22-M (E and ECE), US Air Force AFSSI-5020, US Army AR 380-19, RCMP TSSIT OPS-II, Bruce Schneier, German VSITR, Peter Gutmann (35 passes) and first/last 16 KB; random passes come from AES-256 so the last pass can be **read back and verified**; every verified method is also offered **without the read-back** (faster). SSDs are detected: TRIM afterwards. The drive or disk Windows and Purgia run from cannot be erased, a partition or disk must be confirmed by typing it. **Erase securely with Purgia** in the context menu of files, folders and drives (Settings), and optionally **everything Purgia deletes is overwritten** (cleanup, tools, uninstall leftovers). |
| **System tools** | DISM WinSxS analysis/cleanup (incl. ResetBase), deep Windows Update cleanup, hibernation on/off, restore points, TRIM/defrag, flush DNS, wipe free space (cipher /w), Windows Disk Cleanup (Windows.old), Storage Sense. **Which app is locking a file or folder** (Windows Restart Manager) with polite closing of those apps. **Repair a damaged photo or document** (JPEG, PNG, Office, ZIP). |

**Also:** sidebar with groups that open and close, favorites and search by what you want to do (Ctrl+F), **Purgi the guide** (a click on her tells what the page is for and where to start; can be turned off), guided tour (how Purgia is used and what each page is for; opens once by itself, any time from Help), built-in user guide (Help button or F1 - opens the topic for the current page, search across all topics), smart background monitoring (tray icon, low-space and junk notifications, optional automatic cleanup when the system drive runs low, keeps sleeping apps asleep, browser cache cleanup after the browser closes), automatic cleanup via Task Scheduler (daily, weekly or monthly at a chosen time, only below a free-space limit or while idle, optionally just until enough space is free, own category selection, leaves caches that come back within days, preview, history and notification; no window, safe categories only), context menu items “Analyze with Purgia” (folders and drives), “Uninstall with Purgia” (programs and shortcuts) and “Erase securely with Purgia” (files, folders and drives), freed-space statistics and CSV export, light and dark theme (follows Windows or set in Settings).

Command line: `Purgia.exe --analyze "C:\path"` · `Purgia.exe --uninstall "C:\path\program.exe"` · `Purgia.exe --erase "C:\path"` · `Purgia.exe --auto-clean` · `Purgia.exe --defrag` · `Purgia.exe --tray`

## Safety

- Never enters **junction/symlink** folders - deletion cannot “escape” its target (tested).
- Skips OneDrive cloud placeholders (“online only”).
- Protected folders (drive root, Windows, Program Files, profile, Documents, Desktop, AppData…) are never deleted as a whole; tools do not delete in system areas or `pagefile.sys`/`hiberfil.sys`. Custom rules cannot point to protected or system folders.
- Temporary files are deleted only after a set age (24 h by default).
- Before deleting, Purgia verifies that a file still lies inside the category target.
- Tools (large files, duplicates, …) move files to the **Recycle Bin** by default (unless secure deletion is turned on in Settings - then they are overwritten).
- Exclusions - folders that are never deleted, neither directly nor together with a folder above them.
- Recommendations only open the right page; learning changes their order and what is left out, never what may be deleted. The memory (`%AppData%\Purgia\advisor.json`: category names, sizes, dates, your choices) stays on the PC and can be turned off or erased in Settings.
- Log of all deleted files in `%LocalAppData%\PurgiaData\logs`.
- Registry: changes only for keys that were backed up, and only under the allowed roots of the category. Backups in `%LocalAppData%\PurgiaData\registry-backups`.
- File recovery only reads the source drive; a drive image can only be saved to another drive. Secure overwrite touches only clusters that are still free (verified against the live allocation bitmap) and asks for confirmation.
- Uninstall leftovers: a folder that holds another installed program, a root folder or a protected folder is never offered, nor is one excluded in Settings; items that are only named like the program are listed unselected. Files go to the Recycle Bin (or are overwritten when asked), registry entries are backed up first (`purgia_uninstall_*.reg`, restorable under Registry > Backups), and a restore point can be created before every uninstall.
- Secure erase: the partition and the disk Windows or Purgia run from, and drives with the page file, cannot be erased. Files and free space need a confirmation tick, a partition or disk must be typed (the drive letter or `ERASE <number>`), and every erase ends with a last confirmation; the drive is checked again right before it. Links (junctions, symlinks) are unlinked, never followed, and data shared by another hard link is not overwritten.
- The app starts without UAC; administrator rights can be requested with a button.

## Download

Get the latest release from [Releases](../../releases) - no .NET runtime needed either way:

- `Purgia-win.msi` - recommended: installs into `Program Files` (Windows asks for permission, also for every update). Other programs
  cannot change Purgia there, so it can run the weekly defragmentation itself.
- `Purgia-win-Setup.exe` - installs only for you, without administrator rights, into `%LocalAppData%\Purgia`
  and updates itself in place. It can move to Program Files at any time: Settings › Purgia updates › **Move to Program Files**.
- `Purgia-win-Portable.zip` - no installation: extract it anywhere and run `Purgia.exe`. It updates itself as well.

Some tools (Windows cleanup categories, file recovery, defragmentation, secure overwrite) need administrator rights -
use **Run as administrator** at the bottom left of the window.

> [!NOTE]
>
> The executable is not code-signed, so Windows SmartScreen may warn about it (**More info → Run anyway**).

> [!TIP]
>
> Verify the download by comparing its SHA-256 checksum with the one published in the release:
> `Get-FileHash .\Purgia-win.msi -Algorithm SHA256`

## Requirements

- Windows 10 (1607+) or Windows 11, x64
- To build from source: [.NET SDK](https://dotnet.microsoft.com/download) 10.0

## Building

```powershell
dotnet build Purgia.sln -c Release                        # whole solution
dotnet run --project src\Purgia.Wpf                       # run the app
dotnet run --project tests\Purgia.Core.SmokeTests         # core tests (also run outside Windows)
.\tools\check.ps1                                        # before a push: build, core tests, self-test of the app
.\tools\run-clean.ps1                                    # start Purgia as a new user, your own settings stay untouched
.\tools\status.ps1                                       # what is in stable, in nightly and still waiting
```

The **self-test** (`Purgia.exe --self-test`, run by `tools\self-test.ps1`) opens the real window off-screen and walks through every page
in both themes, the tour, the user guide and Settings, with a temporary data folder. It runs on every push, before a nightly is published
and before a release is packed.

File recovery integration test on real NTFS, FAT32 and exFAT images (Linux, root, ntfs-3g, mtools, dosfstools,
exfatprogs, exfat-fuse, Pillow, ffmpeg): `sudo tests/Purgia.Recovery.NtfsTest/run-ntfs-test.sh`. Both run
automatically on every push ([Build & test](.github/workflows/ci.yml)).

### Releases (Velopack)

Release packages - installer, portable zip and update packages - are built with [Velopack](https://velopack.io):

```powershell
./tools/release.ps1            # output in Releases\ (or double-click Create-Installer.cmd)
./tools/release.ps1 -Upload    # also publishes the GitHub release (needs $env:GITHUB_TOKEN)
```

The usual way is GitHub Actions: increase `<Version>` in `src\Purgia.Wpf\Purgia.Wpf.csproj`, commit, then push a
matching tag - the [Release workflow](.github/workflows/release.yml) builds everything and **publishes** the release
right away. The release notes are generated from the commits since the previous release; installed copies offer the
update in a banner (only a small delta package is downloaded) and show the notes in a "What's new" window after updating.

```powershell
git tag v1.0.10
git push origin v1.0.10
```

#### Update channels

- **Stable** (default) - the published releases above.
- **Nightly** - the [Nightly workflow](.github/workflows/nightly.yml) runs every night at 02:23 UTC and, when `main`
  has new commits since the last nightly, publishes a GitHub **pre-release** (no draft, no manual step) in the Velopack
  channel `nightly`, versioned as the next patch, e.g. `1.0.8-nightly.20261208.15`. Only the last 10 nightlies are kept.
  Run it by hand from Actions › Nightly (tick *force* to build without new commits).

Users pick the channel in Settings › Purgia updates › Update channel. Stable copies never see nightly builds;
switching from Nightly back to Stable offers the newest stable version even though it is lower.

#### VirusTotal check

After every nightly, release and promotion [VirusTotal](.github/workflows/virustotal.yml) checks the published installers and portable zip and
lists the engines that report them in the run's summary; Actions › VirusTotal checks any release by hand. It needs the repository secret
`VT_API_KEY` (free key from virustotal.com). It fails only when Microsoft Defender or at least 4 engines report a file or a file could not be checked, and never blocks a release.

#### Promote a nightly to stable

Actions › [Promote nightly to stable](.github/workflows/promote.yml) › **Run workflow** releases what is in the newest nightly (or in the
one you enter) as the next stable version - no version change and no tag needed. It builds **exactly the commit** of that nightly, so
newer commits on `main` stay out; only the version number and the update channel inside the packages differ. The number is the nightly's
own without the suffix (`1.0.11-nightly.20261224.15` -> `1.0.11`). It is refused when that commit is stable already or when the current
stable version has changes the nightly lacks. *Dry run* only builds the packages. The release is **published right away**.

The update source is set in `UpdateService.RepoUrl` (`https://github.com/LUKICSLA/Purgia`, must be public).
Uninstalling removes the context menu, the scheduled tasks and the monitor autostart. Settings in `%AppData%\Purgia` and the logs, registry
backups, activity and analyzer snapshots in `%LocalAppData%\PurgiaData` stay. They must not be in `%LocalAppData%\Purgia`: `Setup.exe` deletes that
whole folder when it is run again or uninstalled. Data of versions up to 1.0.15 is moved from there at the first start.

A newer `.msi` run over an installed one uninstalls the old version first, and with it the scheduled tasks. The uninstall notes them in
`%AppData%\Purgia\removed-tasks.txt`; the next start creates the automatic cleanup again and offers to turn the weekly defragmentation back on.

#### Program Files and older versions

Copies installed by `Setup.exe` (all versions up to 1.0.13) update as before, from the same packages. After the update Purgia offers once to move
to Program Files; declining changes nothing. The move installs the `.msi` of the same version, and the first start from Program Files takes over the scheduled
cleanup, menus and shortcuts and removes the old program. Settings, logs, backups and history stay.

An update in Program Files is downloaded by a Purgia running as administrator straight into Program Files (`AllUsersInstall.cs`), never taken from a
user folder, where another program could exchange it. That is also why switching from Nightly to Stable there waits for a newer stable version.

`tools\test-install.ps1` tests the whole way from the released version (Windows Sandbox and GitHub Actions only: it installs and removes Purgia for real).

## Structure

```
src/Purgia.Core          - logic (no UI): cleanup rules, safe walking, deletion, analyzer, finders, recovery, carving, defrag, system tools
src/Purgia.Wpf           - WPF interface (MVVM without libraries)
tests/…SmokeTests        - core smoke tests, one file per area
tests/…Recovery.NtfsTest - recovery integration test on real NTFS, FAT32 and exFAT images
tools/release.ps1        - Velopack packaging and upload
installer/               - pictures and texts of the .msi installer; tools/installer-art.ps1 draws the pictures from art.html
tools/*.ps1              - checks before a push, clean start, status of the channels, self-test
tools/find-nightly.ps1   - picks and checks the nightly to promote
web/                     - website (GitHub Pages, deployed by .github/workflows/pages.yml)
.github/workflows        - CI (build + tests), release, nightly and promote workflows
```

Add a new cleanup category in `src/Purgia.Core/Cleaning/CategoryCatalog.cs` (Id, group, name and target folders are enough).
Add a new carving format as a class in `src/Purgia.Core/Recovery/Carving` (header test + length from the file structure) and a line in `CarveFormats`.

## Notes

- **Blue screen in bindflt.sys (0x50):** on some Windows 11 24H2+ PCs a bug in the Bind Filter driver can crash the system during intensive parallel directory walking. Purgia therefore scans with one thread by default and does not enter virtualized folders (WindowsApps, Windows Sandbox, containers). Both can be changed in Settings. The fast scan of NTFS drives does not walk folders at all.
- Analyzer sizes are logical file sizes; WinSxS contains hard links, so the Windows folder may appear larger than it really is.
- Deep scan reassembles fragments that follow each other in free space; fragments stored in reverse order cannot be joined without file-system metadata (the integrity check then marks the file as damaged).
- Secure erase on SSDs: the drive moves data internally (wear leveling), so overwriting a file or the free space cannot reach every old copy. Purgia sends TRIM afterwards, which makes the drive erase the freed blocks itself; erasing the whole disk, the manufacturer's secure erase tool or BitLocker give the strongest guarantee. Files compressed by Windows are unpacked to a new place first, so their old data can stay in the free space until that is erased too. On hard drives one verified pass (NIST SP 800-88, the default) is as safe as 35 Gutmann passes.
- Settings: `%AppData%\Purgia\settings.json` (the previous version is kept as `settings.json.bak` and used when the file gets damaged).

---

## License

Copyright (C) 2026 Lukáš "LUKI" Maár

This program is free software: you can redistribute it and/or modify it under the terms of the
**GNU General Public License v3.0** as published by the Free Software Foundation.
It is distributed in the hope that it will be useful, but **WITHOUT ANY WARRANTY**; without even the
implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See [LICENSE](LICENSE).

## Support

If Purgia is useful to you, you can support its development on [Ko-fi](https://ko-fi.com/lukicsla). ☕
