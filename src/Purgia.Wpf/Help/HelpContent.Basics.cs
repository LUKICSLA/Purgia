namespace Purgia.Wpf.Help;

internal static partial class HelpContent
{
    private static HelpTopic[] BasicsTopics =>
    [
        new("welcome", "Welcome", "\uE946", """
# Welcome to Purgia

Purgia frees disk space and keeps Windows tidy: it cleans cache and temporary files, finds large and duplicate files, uninstalls programs completely, recovers deleted files, defragments drives and erases data for good – all in one free tool.

Purgia never sends your files or their names anywhere. It goes online only for this:

- **GitHub** – the check for new Purgia versions (you can turn it off in Settings), updating Purgia and moving it to Program Files.
- **Windows Update and NVIDIA** – when you click **Check** on the Drivers page or install a driver.
- **winget** – when you check for or install program updates on the Updates page, or click **Check again** on Overview. It uses its own sources and the download server of each program.
- **PowerShell Gallery** – when you click **Install module** on the Updates page.

Links, such as a manufacturer's page or a photo's place on a map, open in your browser.

## New here?

Click **Take the tour** at the top left of this window. It shows in the main window how Purgia is used and what each page is for. It opens by itself once, on the first start of a version that has it; Esc closes it.

## Quick start

1. Open **Overview** – **Recommended for this PC** tells you what is worth doing right now and why. **Show all results** lists how much cache, Recycle Bin, hiberfil.sys, Windows.old and Downloads take up. See [Overview](topic:dashboard).
2. Go to **Cleanup**, keep the **Recommended** categories, click **Analyze** and then **Clean**. See [Cleanup](topic:cleaner).
3. For more space, try **Deep scan** on the Cleanup page and the pages **Disk analyzer**, **Large files** and **Duplicates**.
4. If something important was deleted by mistake, go to **File recovery** as soon as possible. See [File recovery](topic:recovery).

> [!TIP]
> Some cleanup categories and tools need administrator rights. Click **Run as administrator** at the bottom left of the window. See [Administrator rights](topic:admin).

## Where to find things

- **The left sidebar** – all pages in groups. A click on a group opens or closes it; Purgia remembers it. Point at a page to see what it is for.
- **Search** above the pages, or Ctrl+F – type what you want to do, such as *uninstall*, *ram* or *deleted*. Enter opens the first page found.
- **Favorites** – the star next to a page moves it to the top of the sidebar. The right mouse button offers it too, and opens or closes all groups.
- **Settings** (bottom left) – deletion behavior, exclusions, custom cleanup rules, background monitoring, automatic cleanup, updates. See [Settings](topic:settings).
- **Help** (bottom left, or F1) – this guide. F1 opens the topic for the page you are on.
- **Purgi** (bottom left) – the guide. Click her and she tells you what the page is for and where to start. On Overview she shows how the PC is doing. Turn her off in Settings › Guide.
- **Live log** – the panel at the bottom shows what is happening during and after an operation: scanned folders, deleted files, skipped (in-use) files and results.
- **Time left** – shown next to the progress bar when the amount of work is known (erasing, disk tests, drive images, moving folders…). It is an estimate from the recent speed and appears after a few seconds.
- **While Purgia works** the PC does not fall asleep by itself, and Windows asks before it restarts or signs you out.
- **Version number** at the bottom left – click it to see what's new.

## How this guide works

- Type in the search box to search all topics; matches are highlighted.
- Links jump between topics; **Back** (or Backspace, Alt+Left, the mouse back button) returns.
- Ctrl+F jumps to the search box, Esc clears it or closes the window.
"""),

        new("safety", "How Purgia keeps your data safe", "\uEA18", """
# How Purgia keeps your data safe

Purgia deletes files, so it is built to delete only what it should. These rules apply everywhere in the app:

- **Links are never followed.** Purgia never enters junction or symlink folders, so deleting can never "escape" into another folder.
- **Cloud files stay in the cloud.** OneDrive "online only" placeholders are skipped – Purgia never downloads them just to look at them.
- **Protected folders.** The drive root, Windows, Program Files, ProgramData, your profile, Documents, Desktop, AppData and similar folders are never deleted as a whole. Tools never delete anything in system areas, and never touch `pagefile.sys` or `hiberfil.sys` directly.
- **Temporary files have an age limit.** Files in Temp are deleted only after they are older than 24 hours (Settings › Deletion), so files of running installers and programs are left alone. A file unpacked today counts as new even when it carries an old date.
- **Double check before deleting.** Right before a file is deleted, Purgia verifies it still lies inside the folder the category cleans, is not excluded and has not become new again since the analysis. The deep scan deletes only exactly the files it found and showed you.
- **Recycle Bin for tools.** Disk analyzer, Large files, Duplicates, Empty folders and Projects move files to the Recycle Bin by default. Cache in Cleanup is deleted permanently – keeping it in the Recycle Bin would only take up space again.
- **Exclusions.** Folders you add in Settings › Exclusions are never deleted, neither by cleanup nor by tools. A folder that contains an excluded one is not deleted either.
- **Backups of the registry.** Every registry change is saved to a `.reg` file first and can be restored with one click. See [Registry](topic:registry).
- **A log of everything deleted** in `%LocalAppData%\PurgiaData\logs` (Settings › Log).

> [!NOTE]
> File recovery only reads the drive it scans. Secure overwrite touches only clusters that are verified to be free.

## Where your files are

| What | Where |
|---|---|
| Settings (`.bak` is the previous version, used when the file gets damaged) | `%AppData%\Purgia` |
| Logs of deleted files | `%LocalAppData%\PurgiaData\logs` |
| Registry backups | `%LocalAppData%\PurgiaData\registry-backups` |
| Activity, disk analyzer snapshots, tracked installs | `%LocalAppData%\PurgiaData` |

Both folders stay when you uninstall Purgia. Delete them yourself if you don't need them any more.
"""),

        new("admin", "Administrator rights", "\uE7EF", """
# Administrator rights

Purgia starts **without** administrator rights (no UAC prompt). Most things work that way. Some need more rights, because they touch files of Windows itself or read drives directly:

- Cleanup categories for **Windows** (Windows Temp, Windows Update downloads, Delivery Optimization, memory dumps, system logs, Defender history) – they are marked **admin** in the list.
- The deep scan sees more of the other users' folders.
- **File recovery**, **Defragmentation**, **Secure erase** of free space, partitions and disks, **Previous versions**, **Deletion history**.
- **Drivers** – installing and removing.
- Startup items, scheduled tasks and registry entries **for all users**.
- Most **System tools** (DISM, hibernation, restore points).
- **Memory** - flushing the modified list, purging the standby list, deep cleaning, and trimming processes of other accounts.
- **Installer leftovers** - reading the installed programs of all users and changing `C:\Windows\Installer`.

Click **Run as administrator** at the bottom left of the window. Purgia restarts with administrator rights; the bottom left then says *Running as administrator*.
"""),

        new("dashboard", "Overview", "\uE80F", """
# Overview

The start page: your drives at a glance and the fastest ways to free space.

## Recommended for this PC

You don't have to know which page to open. When Purgia opens, it looks at the free space and how fast it shrinks, cache, the Recycle Bin, Windows.old, Downloads, startup programs and the state of the disks, and shows **up to three steps** – the most important first, each with the reason and a button that takes you to the right page. If nothing needs doing, it says so. Nothing is changed or deleted without you.

- **The score** from 0 to 100 sums up free space and its trend, cache worth cleaning, startup programs, the state of the disks and outdated programs. Whatever costs points has a recommended step.
- **Show all results** opens the details: what the score is made of, including what is fine, and where space can be freed (cache, Recycle Bin, `hiberfil.sys`, Windows.old, Downloads).
- **Check again** repeats the check and also asks winget for outdated programs. The automatic check does not use the network.
- **Not now** hides a step for a week, the next time for a month and then for half a year. It returns sooner if the problem gets worse. Serious problems, such as a failing disk, can't be hidden.
- **It learns.** After a cleanup Purgia notices how fast each category fills up again. A cache that is back within a week is no longer counted, because cleaning it has little effect – [Cleanup](topic:cleaner) marks it too. If it stays small after a later cleanup, it counts again.

Everything stays on this PC in `%AppData%\Purgia\advisor.json`: category names, sizes, dates and which steps you took or put off. Turn it off or erase it in [Settings](topic:settings).

At the top you see when [automatic cleanup](topic:monitoring) last cleaned and when it runs next.

## Drives

Every drive with its used and free space. **Analyze usage** opens the [Disk analyzer](topic:analyzer) for that drive.

**Disk-full forecast:** Purgia samples the free space every day. After a few days it shows how fast each drive fills up and roughly when it will be full.

## Where to find more space

**Free up space** on a drive makes a plan for the space you need, see [Free up space](topic:freespace). Below are shortcuts to [Large files](topic:largefiles), [Duplicates](topic:duplicates), [Projects](topic:projects) and [System tools](topic:tools).
"""),
    ];
}
