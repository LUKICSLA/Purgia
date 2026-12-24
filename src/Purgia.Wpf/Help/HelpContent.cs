namespace Purgia.Wpf.Help;

/// <summary>One help topic: id (for links and F1 context), title, Segoe icon and Markdown text</summary>
/// <remarks>
/// Page topics use the page's <see cref="ViewModels.PageViewModel.HelpId"/> as id, so F1 opens them.
/// Markdown subset: # ## ### headings, paragraphs, "- " and "1. " lists, | tables |, &gt; [!TIP] / [!NOTE] / [!IMPORTANT] /
/// [!WARNING] / [!CAUTION] callouts, **bold**, *italic*, `code`, [links](topic:id#heading) and https:// links.
/// </remarks>
internal sealed record HelpTopic(string Id, string Title, string Icon, string Markdown);

/// <summary>The built-in user guide (Help window, F1)</summary>
internal static class HelpContent
{
    public static readonly IReadOnlyList<HelpTopic> Topics =
    [
        new("welcome", "Welcome", "\uE946", """
# Welcome to Purgia

Purgia frees disk space and keeps Windows tidy: it cleans cache and temporary files, finds large and duplicate files, uninstalls programs completely, recovers deleted files, defragments drives and erases data for good – all in one free tool.

Purgia never sends your data anywhere. The only network requests are the optional check for new Purgia versions and – only when you click **Check** on the Drivers page – Windows Update and NVIDIA's driver lookup.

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

        new("cleaner", "Cleanup", "\uE74D", """
# Cleanup

Deletes cache, temporary files and other junk that programs and Windows create again when they need it.

## How to clean

1. Choose categories on the left. **Recommended** selects the safe defaults, **All** and **None** do what they say. Your choice is remembered.
2. Click **Analyze**. Each category shows its size and file count; nothing is deleted yet.
3. Click a category to see its description, the folders it cleans and the **largest files found**.
4. Click **Clean**. Purgia shows a summary and asks for confirmation (can be turned off in Settings › Deletion).

If an application that holds the files open is running (a browser, Teams, Steam…), Purgia offers to **close it politely** – exactly like clicking X, so it can still ask you to save your work. Files that are still in use are skipped, and afterwards Purgia tells you which programs held them.

> [!NOTE]
> Cleanup deletes **permanently** – cache in the Recycle Bin would just take up space again. Passwords, history, cookies and sign-ins are kept; the **Privacy** group (history, sessions, cookies) is off by default.

## Categories

| Group | What it cleans |
|---|---|
| Windows | Temp folders, Windows Update downloads, Delivery Optimization, error reports, memory dumps, logs, thumbnail cache, DirectX cache, Recycle Bin |
| Browsers | Cache of Chrome, Edge, Brave, Vivaldi, Opera, Opera GX and Firefox – all profiles |
| Applications | Teams, Discord, Slack, VS Code, Cursor, Spotify, Steam, Epic Games, Zoom, Adobe, OneDrive… |
| Graphics & games | NVIDIA, AMD and Intel shader caches, extracted driver installers |
| Development | NuGet, npm/Yarn/pnpm, pip, Go, Gradle, Maven, Cargo, JetBrains, Playwright, Electron, Unity |
| Privacy | History, sessions and cookies of browsers, recent documents (off by default) |
| Custom rules | Your own folders – see [Custom cleanup rules](topic:settings#custom-cleanup-rules) |

Only categories that exist on this PC are shown. Categories marked **admin** are cleaned only partially without [administrator rights](topic:admin).

## Deep scan

**Deep scan** searches the whole PC for junk the categories don't know about:

- **Caches of any application** – Chromium, Electron and WebView2 caches in AppData. They are recognized by their own file layout, not just by a folder called "Cache", so a folder that only looks like a cache is left alone.
- **Forgotten temporary files** (`*.tmp`, `*.temp`) older than 7 days.
- **Unfinished downloads** (`.crdownload`, `.part`…) older than 7 days.
- **Office lock files** (`~$…`) left next to documents after a crash.
- **Thumbs.db** and **.DS_Store** files in folders.
- **Memory dumps** of crashed applications and **CHKDSK fragments** (`FOUND.000`) – these two are not pre-selected.

The findings appear at the top of the list in the group **Deep scan – found on this PC** and are cleaned like any other category. System folders, `.git` and `node_modules`, cloud placeholders, your exclusions and folders the regular categories already clean are skipped. Only exactly the files the deep scan found can be deleted.

> [!TIP]
> The deep scan goes through all your drives, so it takes longer than Analyze – minutes rather than seconds on a big drive.
"""),

        new("freespace", "Free up space", "\uE74C", """
# Free up space

You need a certain amount of space and don't want to go through every page. Say how much, and Purgia puts together the **least risky steps that are enough**.

1. Enter how many GB you need and choose the drive. The suggested number brings the drive to about 15 % of free space.
2. Click **Make a plan**. Purgia only measures, nothing is deleted.
3. Steps with a check box are done right here by **Do the ticked steps**. The others open the page where you choose what goes.

## The order of steps

| Mark | What it means |
|---|---|
| Safe | Cache and temporary files, programs create them again. Only categories without a warning that you have not turned off in [Cleanup](topic:cleaner). |
| Safe, but comes back | Caches that filled up within days after the last cleanup. They help only for a while, so they come after the other caches. |
| Take a look first | The Recycle Bin, finished [downloads](topic:downloadstidy), build output of old [projects](topic:projects), older [cloud files](topic:cloudfiles) that can stay only in the cloud. |
| Your decision | Windows.old, hibernation, and videos, archives and installers over 100 MB you have not changed for half a year. |

Steps marked **needed for the goal** are enough together. Purgia never takes a riskier step while a safer one is left. The slow search for large files runs only when the safer steps are not enough.

## Is it really free now?

The bar shows how much free space the drive **really gained** since the plan was made. It is measured on the drive, not added up from estimates.

> [!NOTE]
> Downloads and large files go to the Recycle Bin, so the space is free only after it is emptied. When you come back to this page, the Recycle Bin appears among the steps with its new size.

Your exclusions are respected everywhere. Folders of games and programs are not searched for large files – uninstall those in [Applications](topic:apps).
"""),

        new("registry", "Registry", "\uE8F1", """
# Registry

Finds registry entries that point to things that no longer exist, and removes them safely.

## How it works

1. Click **Check**. Purgia runs 9 checks: orphaned uninstall entries, startup entries (Run/RunOnce) pointing to missing programs, App Paths, MUICache, compatibility entries, SharedDLLs, help files, Windows Installer folders and privacy traces (Win+R history, address bar, recent documents and dialogs).
2. Review the findings and uncheck anything you want to keep.
3. Click **Fix selected**.

An entry is reported only when Purgia can **prove** that its target does not exist on a connected local drive – entries pointing to network or removable drives are left alone.

## Backups

Every fix first creates a `.reg` file with the state before the change. On the **Backups** tab, **Restore backup** puts it back with one click; **Open folder** shows the files. Uninstall leftovers removed on the [Applications](topic:apps) page are backed up here too.

> [!NOTE]
> Cleaning the registry does not make Windows noticeably faster – it removes clutter and broken references. Entries under HKLM need [administrator rights](topic:admin).
"""),

        new("activity", "Activity", "\uE9D2", """
# Activity

What Purgia did on this PC, as numbers and charts: files deleted, space freed, cleanups, files checked and more.

1. Choose the period at the top right – 7, 30 or 90 days, or 12 months.
2. Click a number to see it in the big chart, day by day.
3. Point at a column to see the date and the exact value.

- Work done by [automatic cleanup and the monitor](topic:monitoring) is counted too.
- **Space freed** counts files in the Recycle Bin only when Purgia empties it, because until then they still take up space. Emptying it does not count them as deleted files again.
- **Files checked** counts every file a scan has looked at. The same file is counted again in the next scan.
- Days from before Purgia had this page are filled in from its log. The log does not know everything, so those days may show less.
- Only numbers are stored, without names of files or programs. They stay on this PC for about a year.

To see which files were deleted, open [Deletion history](topic:deletionhistory) or the log folder in [Settings](topic:settings).
"""),

        new("startup", "Startup", "\uE7E8", """
# Startup

What starts with Windows – and what slows the start down.

1. Look through **Startup programs** and switch off those you don't need right after sign-in. They still run when you open them.
2. Do the same on the **Scheduled tasks** tab.
3. Click **Refresh** on the **Boot time** tab to see what Windows itself measured as slow.

## Startup programs

Programs started after you sign in, with their publisher and command. The **Enabled** switch works exactly like in Task Manager: nothing is deleted, the program just doesn't start automatically. Entries whose file no longer exists are marked *file missing*. **Open location** shows the file in Explorer.

## Scheduled tasks

Tasks that run at sign-in or boot. Disable the ones you don't need the same way.

## Boot time

The duration of recent boots, and the programs, drivers and services that **Windows itself measured** as slowing the boot down (from the Diagnostics-Performance log). Click **Refresh** to load it.

> [!TIP]
> To quiet an app completely – startup entry, scheduled tasks and services at once – use [Performance](topic:performance) instead.

Items for all users can be changed after running as [administrator](topic:admin).
"""),

        new("performance", "Performance", "\uE945", """
# Performance

Puts background apps to sleep, so they stop running and starting by themselves until you need them.

## How it works

1. Click **Scan**. Purgia groups everything each app starts by itself – startup entries, scheduled tasks and auto-start services – with its running processes and memory use.
2. Select an app to see what it starts.
3. Click **Put to sleep**. Optionally **Also its services** (they then start only when needed) and **Close it now**.

**Wake up** restores every item exactly as it was, delayed services included. **Cancel** while an app is being put to sleep switches back on what was already off. Nothing is uninstalled.

Some apps switch their startup items back on after an update. With background monitoring on, Purgia puts them back to sleep (Settings › Smart monitoring).

> [!NOTE]
> Security software and hardware helpers (drivers' control panels, input devices…) are always kept awake.
"""),

        new("memory", "Memory", "\uE950", """
# Memory

Watches RAM, the commit charge (page file) and video memory (VRAM), and frees memory held by inactive applications.

It never deletes files or application data. Cleaning only **trims the working set** of the applications you choose: their pages move out of RAM (to the standby or modified list or the page file), and Windows loads them back as soon as the application needs them. Nothing is cleaned automatically - every cleaning needs a review, safety checks and two confirmations.

> [!NOTE]
> Windows manages memory well by itself. Cleaning helps only when memory is really short; pages that are loaded back can cause a short slowdown. Applications reload what they use, so used memory grows again - that is normal.

## Quick start

1. On **Overview**, check the memory status at the top right.
2. Click **Clean RAM**, **Optimize for speed** or [Deep clean](topic:memory#deep-cleaning). This only prepares a selection - nothing is cleaned yet.
3. On **Review and clean**, tick the applications and the data you want to clean.
4. Click **Confirm and clean**, read the safety checks in the first question and answer **Yes**, then answer the final question *Do you want to clean the RAM memory?* with **Yes**.
5. **Report and log** shows exactly which processes and data were cleaned.

## Overview

- **Used RAM** and **Free memory** - green = healthy, yellow = busy, red = critical.
- **VRAM** - dedicated video memory in use (needs Windows 10 1709 or newer and a WDDM 2.x driver). If the total size is unknown, only the used amount is shown.
- **Reclaimable (estimate)** - the working sets of all unprotected candidates together: an upper estimate of what a full cleaning could free.
- **Standby cache** - memory Windows keeps as file cache. It is already available to applications.
- **Protected / candidates / warnings** - how many processes are protected, eligible for cleaning, or flagged as suspicious.
- **Commit (page file)** - how much of the commit limit (RAM + page file) is in use. High commit means a risk of running out of memory.
- **Memory status** (top right): *MEMORY OK*, *HIGH MEMORY PRESSURE* (RAM or commit at 85 % or more) or *CRITICAL - OVERFLOW RISK* (RAM at 95 % or commit at 93 % or more).
- **Graph** - RAM usage during the last two minutes.

The figures update every second while the Memory page is open; processes are read every 2 seconds. Nothing runs while you are on another page.

## Review and clean

- The list groups applications into **Browsers**, **Communication**, **Games & launchers**, **Development**, **Media**, **Office & cloud** and **Other**. Tick a category on the left to select all of its unprotected processes, or tick single processes. Protected processes are grey and can't be ticked. Processes under 30 MB are left out.
- Hover over a process to see when it started, how long it runs, and when it was last active.
- **Data to clean**: *Application working sets*; *Purgia itself* (the .NET garbage collector of Purgia); *Modified list* (writes changed pages to disk); *Standby list* (purges the low-priority cache). The last two need [administrator rights](topic:admin).
- **Select safe** ticks every unprotected application, **Clear all** unticks everything, **Refresh** reads the processes again.
- **Confirm and clean** runs the safety checks and asks twice. The default answer is always **No**.

## Deep cleaning

For the times when you need as much free RAM as possible - before a game, a virtual machine or a large render. It needs [administrator rights](topic:admin); without them the options are disabled. **Deep clean** on Overview ticks everything this PC supports, or tick the options yourself on **Review and clean**:

| Option | What it does |
|---|---|
| Working sets of all processes | Empties the working sets of every process - Windows and services included, not only the ticked applications. Blocked above 80 % commit. |
| Whole standby list | Purges the entire standby list (all priorities), not only its low-priority part. |
| System file cache | Drops the cached parts of open and recently used files. |
| Combine memory pages | Merges identical memory pages into one shared copy (Windows 10+). The report shows how many pages were combined. |
| Registry cache | Writes the registry changes kept in memory to disk and releases that memory. |

The operations run in this order: file cache, all working sets, modified list, standby list, page combining, registry cache - so pages released by the first steps are freed by the later ones. Each one runs under a 15 s watchdog, and the report lists the result of every step.

> [!WARNING]
> Deep cleaning throws away the cache Windows built up to make your PC fast. Afterwards Windows and applications read their data from disk again, so the PC can feel slower for a minute or two. Use it when you need the memory right now, not as a routine.

## Processes

All processes with their working set (**WS**), private memory, CPU use and status, updated every 2 seconds. Hover over a column header for an explanation and over a row for details.

- **Trim selected** trims one process after a confirmation.
- **End process** ends a process after a confirmation (a second one if the process is active right now). Unsaved work in it is lost. System, critical and service processes can **never** be ended.

### Warnings

- **Possible memory leak** - private memory keeps growing (about +40 MB in one minute or +100 MB in three minutes) without real drops.
- **Not responding** - the application has a window but does not react (stuck).
- **Idle data** - no activity for 5+ minutes, more than 150 MB in RAM and no window.
- **Possible handle overflow** - more than 20,000 open handles, typical for resource leaks.

Trimming moves the pages of a leaking application out of RAM, but it can't repair the leak. Only restarting the application releases leaked memory for good.

## Report and log

- **Last cleaning** - every cleaned process with its category, PID, working set before and after and the freed amount, with a total.
- **Summary** - total cleaned, free RAM before and after, the result of every data type and the session total.
- **Operation log** - every step: MARK, SWEEP, GC, OPTIM, DEEP, GUARD, SAFETY, WATCHDOG, MONITOR, KILL. **Clear log** empties it (the report stays). Cleanings and ended processes are also written to Purgia's log file.

## How it works

- **MARK** - all processes are read. Everything that must not be touched is protected: Purgia itself, the kernel, critical and system processes, services, the foreground window, busy or allocating processes and processes with a debugger. Everything else above 30 MB is a candidate.
- **SWEEP** - the working set of every selected candidate is trimmed. Memory contents are never read or changed - the pages are only released from RAM.
- **GC** - Purgia runs its own .NET garbage collector.
- **OPTIM** (optional, administrator) - flushes the modified list and purges the low-priority standby list.
- **DEEP** (optional, administrator) - the deep cleaning operations above.

## Safety

- **Confirmation and safety checks** - nothing is cleaned without them; the engine itself refuses to run unconfirmed. The checks cover a cooldown of 10 s between cleanings, memory pressure, commit headroom, the selection and administrator rights. A **BLOCKED** check stops the cleaning.
- **Memory Guard** (Overview) - skips busy, allocating and debugged processes, checks the process identity (PID + start time) so a reused PID is never touched, and waits 30 s before touching the same process again. Turning it off asks first.
- **Blue screen protection** - processes Windows marks as critical, the kernel, smss, csrss, wininit, services, lsass and other system processes are always excluded and can never be ended, even with Memory Guard off.
- **Overflow protection** - cleaning is blocked when the commit charge is critical or the headroom is low, because moving pages to a full page file can make Windows unstable. Flushing the modified list is blocked above 80 % commit.
- **Stuck protection** - every trim runs under a 4 s watchdog; a process that does not answer is quarantined until Purgia restarts. A whole cleaning is limited to 45 s.
- **No access to other memory** - Purgia opens other processes only with the right to query and set their memory quota, never to read or write their memory.

## Glossary

- **Working set (WS)** - the part of a process's memory that is in RAM right now.
- **Private bytes** - memory committed only to one process; growth without limit points to a leak.
- **Commit charge / commit limit** - memory promised to processes versus the size of RAM + page file.
- **Page file** - disk space Windows uses when RAM is full.
- **Standby list** - cached pages that can be reused immediately; they count as available memory.
- **Modified list** - changed pages waiting to be written to disk.
- **VRAM** - the graphics card's own memory.
- **Memory leak** - a program keeps allocating memory it never releases.
"""),

        new("apps", "Applications", "\uE71D", """
# Applications

Installed programs with their size, date and publisher – and a complete uninstall that also removes what the program's own uninstaller leaves behind.

## Complete uninstall

1. Select one or more programs. **Silent where possible** uses the quiet uninstall (or MSI) mode; **Create a restore point first** is recommended.
2. Click **Uninstall**. The program's own uninstaller runs; Purgia waits for it, also when it restarts itself from Temp.
3. Purgia then looks for **leftovers**: folders, shortcuts, registry keys, startup entries, services and scheduled tasks. Choose **Fast** or **Deep** scan – the deep scan also looks one folder level deeper, in Temp and Documents, and searches the whole registry for anything pointing to the program's folders.
4. Items that surely belong to the program are selected; items only named like it are offered unselected. **Remove selected**, or **Keep all**.

Files go to the Recycle Bin (or are overwritten with **Overwrite files securely**), registry entries are backed up first and can be restored under [Registry › Backups](topic:registry#backups).

> [!IMPORTANT]
> A folder that holds another installed program, a root folder or a protected folder is never offered for removal. Neither is a folder excluded in [Settings](topic:settings#exclusions), or one that contains it.

## Force removal

For programs whose uninstaller is missing or broken: Purgia removes the program's folders and entries directly, with the same leftover check.

## Install with tracking

**Install with tracking…** records program folders, shortcuts, registry, services and tasks before and after an installation. Everything the installer added can be removed later on the **Tracked installs** tab (**Remove everything it added**) – also for programs without an uninstall entry. Items that are not named like the program or its publisher are listed unselected, because another program may have added them at the same time.

## Old leftovers

**Find old leftovers** looks for folders no installed program uses (program folders without programs, data folders unused for half a year), settings that point only to deleted folders and broken shortcuts of programs uninstalled long ago.

## Browser extensions

Extensions of Chrome, Edge, Brave, Vivaldi, Opera and Firefox with their state, store origin and whether they can access all websites. **Open in browser** opens the extension's page; Firefox add-ons can be removed directly.

> [!TIP]
> Turn on **Uninstall with Purgia** in Settings › Explorer to uninstall right from the context menu of a program or shortcut.
"""),

        new("updates", "Updates", "\uE895", """
# Updates

Finds outdated programs and updates them in bulk, silently.

1. Click **Check**. Purgia asks winget (the Windows Package Manager) which installed programs have a newer version.
2. Select the programs and click **Update selected**. Follow the progress in the live log below.

If the PowerShell module Microsoft.WinGet.Client is missing, **Install module** adds it (Purgia also works with winget's text output).

> [!NOTE]
> winget is part of Windows 10 (newer builds) and Windows 11 as *App Installer*. If it is missing, install App Installer from the Microsoft Store.

Updates of Purgia itself are in [Settings](topic:settings#purgia-updates).
"""),

        new("drivers", "Drivers", "\uE964", """
# Drivers

Newer drivers from trustworthy sources, and removal of old driver versions that take up gigabytes.

## Available updates (Windows Update)

Click **Check**. Purgia asks Windows Update for drivers signed by Microsoft and offered for exactly this hardware – no third-party driver databases. Select them and click **Install selected**; a restore point is created first (**Create a restore point first**), and Purgia asks for a restart when needed.

## From manufacturer

Graphics drivers often reach the manufacturer's website months earlier than Windows Update.

- **NVIDIA** cards are checked through NVIDIA's official driver lookup (no hardware details are sent). **Download and install** downloads the installer only from NVIDIA's server over https and starts it only with a valid NVIDIA signature.
- **AMD** and **Intel** have no public lookup – **Manufacturer's driver page** opens their official detection page.

## Old drivers

Windows keeps every driver version ever installed in the Driver Store – a graphics driver is often 1 GB or more. **Scan** lists:

- older versions of drivers that have a newer version installed (pre-selected),
- drivers of devices that are no longer connected (unchecked),
- drivers no device uses (unchecked).

**Remove selected** uses `pnputil` without force, so Windows itself refuses to remove a driver a connected device uses. **Back up first** exports the drivers, and a restore point is created. Drivers needed to start Windows are marked.

## Installed drivers

An overview with date and age; unsigned and very old drivers are marked.
"""),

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
3. Check the files you don't need and delete them (to the Recycle Bin), or use **Secure delete** to overwrite them.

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

Checks **PDF, Word, Excel, PowerPoint (also 97-2003), OpenDocument, Visio, Outlook messages, PNG and WebP** for author, last saved by, company, manager, **comment and tracked-change authors**, custom fields, embedded previews and the software used. PDFs are also checked for hidden JavaScript, attached files and earlier saved versions. When a PDF has metadata Purgia cannot read or clean, it says so.

Select a file to see its metadata – red means it names a person, a company or a place. **Remove personal metadata** cleans the file without touching the text, tables, pictures or formatting and keeps the file date.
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
5. **Recover selected…** to a folder on another drive. **Keep folder structure** keeps the original folders; modification times are kept.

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

        new("defrag", "Defragmentation", "\uEDA2", """
# Defragmentation

Puts the pieces of fragmented files back together, so a hard drive reads them faster. Works on **NTFS, FAT32 and exFAT**, also external drives (the Windows optimizer doesn't support exFAT at all).

1. **Analyze fragmentation** draws the **Disk map** (used space, free space, fragmented files in red) and lists the most fragmented files.
2. **Defragment selected** for single files, **Analyze folder…** for one folder, or **Defragment drive** for the whole drive.

The whole drive can be defragmented **quickly** (files with 5 or more fragments up to 1 GB) or **fully** – a full run also consolidates free space into one large block and can move large files to the end of the drive, so the fast start of a hard drive stays for files used often.

**Weekly defragmentation of hard drives while the PC is idle** schedules it automatically; SSDs are skipped. Purgia installed in Program Files does it itself (NTFS, FAT32 and exFAT). Other copies schedule the Windows optimizer (NTFS and FAT32): in your user folder any program could replace Purgia and get administrator rights through the task. See [Settings](topic:settings#purgia-updates) for the move to Program Files.

> [!IMPORTANT]
> **SSDs don't need defragmentation** – it only wears them. For SSDs use **Optimize drive** (TRIM). Purgia detects SSDs.

On NTFS the analysis reads the file table of the drive instead of opening every file, see [fast scan](topic:analyzer#fast-scan).

Defragmentation needs [administrator rights](topic:admin).
"""),

        new("secureerase", "Secure erase", "\uE72E", """
# Secure erase

Destroys data for good, so no recovery tool can bring it back. Use it before selling or giving away a PC or a drive.

## What can be erased

- **Files and folders** – including their alternate data streams and the slack of the last cluster; names are scrambled by renaming.
- **Free space** of a drive – files deleted earlier can no longer be recovered; existing files stay. If Purgia cannot fill the whole drive, it tells you how much was not reached.
- A whole **Partition** – optionally formatted again (same file system and name).
- A whole **Disk** – all partitions removed and every sector overwritten; optionally made usable again with one empty partition.

> [!TIP]
> Files compressed by Windows (for example on the [Compression](topic:compression) page) are unpacked to a new place before they are overwritten, so their old data can stay in the free space. Erase the **Free space** too; Purgia reminds you.

## Method

From one pass of pseudorandom data or **NIST SP 800-88 Clear** (enough for modern drives) to standards like DoD 5220.22-M or Gutmann (35 passes). Random passes come from AES-256, so the last pass can be read back and verified.

Methods with **verified** in the brackets read the last pass back. Each of them is also offered without it: the same passes, no read-back. It is faster, but Purgia cannot tell whether the drive really stored everything, so choose the verified one if you need to follow the standard.

**TRIM afterwards** is recommended on SSDs.

> [!CAUTION]
> Erased data **cannot be recovered** by anyone – not by Purgia, not by a recovery lab. Files and free space need a confirmation tick; a partition or disk must be typed (the drive letter or `ERASE <number>`), and every erase ends with a last confirmation.

The drive Windows and Purgia run from, and drives with the page file, cannot be erased. Links are unlinked, never followed. When a file has more names (hard links) and you erase only one of them, that name is removed and the data stays for the others. Right before a partition or disk is erased, Purgia checks that it is still the drive you chose.

> [!TIP]
> **Erase securely with Purgia** can be added to the context menu of files, folders and drives, and Purgia can overwrite **everything it deletes** – both in [Settings](topic:settings#secure-deletion).
"""),

        new("health", "Disk health", "\uE95E", """
# Disk health

The state of your SSDs and hard drives according to Windows: **health**, **temperature**, **wear**, **data written**, **power-on hours** and **errors**. Click **Refresh** to read it again.

**Wear** is the share of the rated life an SSD has used. Purgia asks the drive itself, because Windows shows 0 % also for drives that do not tell it. It is a whole number, so a drive stays **under 1 %** for a long time. **Not reported by the drive** means that neither the drive nor Windows gives a usable value – often with USB enclosures and some SATA brands. Run Purgia as administrator to read SATA drives.

## What Purgia watches

Purgia stores a few counters of each drive once a day, only on this PC. A number that **grows** says more than one that has been there for years, so the card warns about:

- **bad, unreadable or unrepaired sectors** – back up your data; a growing number means the drive is failing,
- **spare cells running out**, a drive that predicts its own failure or a self-test that found a fault,
- **damaged transfers** over the SATA cable – usually the cable, not the drive,
- **heat** – the drive slows down to protect itself; a heatsink or better airflow helps,
- **a slower connection** than the drive can use – another port, slot or cable may help,
- **unexpected power cuts** – often the power supply or switching the PC off without shutting down.

After a few days it also shows how much you **write a day**, and once at least 3 % of the rated life is used, how long the rest lasts at that pace. **Details** list everything the drive reports, with the firmware and serial number for a warranty claim.

Problems also appear in the steps on the [Overview](topic:dashboard), and the [monitor](topic:monitoring) checks the disks once a day.

## Short test

The drive tests itself in about 2 minutes. Your data is not changed and you can keep using the PC. It needs administrator rights, and not every drive offers it. Windows allows it on NVMe drives only about once in 10 minutes.

## Speed test

**Run speed test** measures uncached sequential read and write and random 4 KB reads, and gives a verdict – HDD, SATA SSD, NVMe or a slow USB drive.

> [!WARNING]
> If a drive reports errors or bad health, **back up your data now**. For a dying drive, make a drive image in [File recovery](topic:recovery#more-tools) before anything else.

To find bad sectors and the files on them, run a [Surface test](topic:surfacescan).
"""),

        new("surfacescan", "Surface test", "\uE9D9", """
# Surface test

Reads every sector of a disk and measures how long the drive needs for each block. It finds **bad sectors** (unreadable) and **slow sectors** (the drive had to retry – the first sign of wear), and tells you **which files lie on them**.

The test works below the file systems, so it covers **any partition**: NTFS, FAT, exFAT, ReFS, but also Linux (ext2/3/4, Btrfs, XFS, swap), Mac (APFS, HFS+), encrypted drives (BitLocker, LUKS) and unallocated space. Purgia recognizes these file systems and shows them in the partition list.

> [!NOTE]
> The test **only reads** – nothing on the disk is changed. It is safe also for the Windows drive and while you work. It needs [administrator rights](topic:admin).

## Running a test

1. Pick the **disk** at the top right. The list shows its partitions with the file system Purgia found in each.
2. Choose the **Range** – the whole disk, one partition or unallocated space.
3. Choose the mode:
   - **Read** reads every sector into memory, bypassing the Windows cache. The most thorough.
   - **Verify** asks the drive to check the sectors itself without sending the data – faster. Some USB adapters and NVMe drives don't support it; Purgia then switches to reading.
4. Click **Start surface test**. It can be cancelled at any time; the map keeps what was tested.

A full read of a hard drive takes roughly 2–3 hours per TB; an SSD is much faster. Windows does not go to sleep while the test runs.

## The map

Every cell is a group of blocks, colored by the slowest response in it:

| Color | Response | Meaning |
|---|---|---|
| Pale to deep teal | under 5 / 20 / 50 ms | Healthy |
| Yellow | under 150 ms | Acceptable on a hard drive, slow on an SSD |
| Orange | under 500 ms | Weak sector – the drive had to retry |
| Red | 500 ms and more | Very weak – about to fail |
| Dark with a cross | unreadable | Bad sector |

Isolated slow blocks on a busy system drive can be caused by other programs reading at the same time; repeat the test – real weak sectors stay slow. The graph on the right shows the read speed along the disk; a hard drive gets slower towards its end, a sudden dip means a problem area.

## Bad sectors and affected files

With **Pinpoint bad sectors** on, an unreadable block is read again in smaller parts to find the exact sectors (at most 32 per block, to spare a failing drive). After the test Purgia looks up what lies on each bad sector:

- **File damaged** – the file name; restore it from a backup or [Previous versions](topic:previousversions).
- **File system** – NTFS/FAT structures, a folder index or the partition table itself. These can make many files unreadable; back up right away.
- **No data** – free or unallocated space, or the page file. Nothing is lost.
- **Unknown** – a file system Windows cannot read (Linux, Mac, locked BitLocker). Purgia gives the block number and the command to find the file there, e.g. `debugfs icheck` for ext4.

**Find affected files** runs the lookup again – e.g. after you gave a partition a drive letter. **Export CSV** saves the list.

> [!WARNING]
> If the test stops with **many unreadable blocks in a row**, the disk is probably failing. Don't keep testing it – **copy your data first**, ideally as a drive image in [File recovery](topic:recovery#more-tools).

## Repairing the file system

At the bottom, pick a partition with a drive letter:

- **Check file system** runs chkdsk read-only and only reports errors.
- **Repair (chkdsk /r)** repairs the file system, reads every sector, marks the bad ones so they are never used again and moves readable data away from them. The drive is dismounted first (save open files on it). The Windows drive is repaired at the next restart.

chkdsk works on NTFS, FAT and exFAT. ReFS repairs itself; Linux and Mac file systems are repaired with their own tools (`e2fsck -c`, `xfs_repair`, Disk Utility First Aid).

> [!TIP]
> Bad sectors on an **SSD** are a serious sign: its controller hides worn cells by itself, so read errors appear only when spare cells run out. Check [Disk health](topic:health) and plan a replacement.
"""),

        new("tools", "System tools", "\uE90F", """
# System tools

Windows maintenance in one place. Select a tool, read its description and run it; the **Output** shows what happened. Tools marked **admin** need [administrator rights](topic:admin).

- **Analyze / Clean up component store (WinSxS)** with DISM, and **Clean up components permanently (ResetBase)** – frees more, but installed updates can no longer be uninstalled.
- **Deep Windows Update cleanup**.
- **Turn off hibernation** – deletes `hiberfil.sys` (often several GB), but also disables Fast Startup. **Turn on hibernation** brings it back.
- **Space used by restore points** and **Manage restore points**.
- **Optimize drive** (TRIM on SSDs, defragmentation on hard drives) and **Flush DNS cache**.
- **Wipe free space** (cipher /w).
- **Windows Disk Cleanup (including Windows.old)** – Windows.old is the previous Windows installation left after an upgrade.
- **Storage Sense settings** and **Installed apps** in Windows Settings.
- **Which app is locking a file?** / **Which apps are locking files in a folder?** – and closing those apps politely.
- **Repair a damaged photo or document** (JPEG, PNG, Office, ZIP).
"""),

        new("settings", "Settings", "\uE713", """
# Settings

Open **Settings** at the bottom left. **Save** applies the changes, **Defaults** resets them.

## Appearance

Light, dark, or **Like Windows** (follows Personalization › Colors).

## Deletion

- **Move files deleted in tools to the Recycle Bin** – Disk analyzer, Large files, Duplicates, Empty folders and Projects. Cache in Cleanup is always deleted permanently.
- **Show a confirmation before cleaning**.
- **Delete temporary files only when they are older than** N hours (24 by default) – protects files used by running programs and installers.

## Secure deletion

**Overwrite everything Purgia deletes** – cleanup, tools and uninstall leftovers are overwritten so they cannot be recovered. The Recycle Bin is skipped and deleting takes longer. One pass is enough; on SSDs TRIM matters more than passes. See [Secure erase](topic:secureerase).

## Exclusions

Folders Purgia never deletes – neither when cleaning nor in tools, nor in the deep scan.

## Custom cleanup rules

Your own folders to clean – a download folder of an app, render outputs, old logs. Set the **Folder**, **File masks** (e.g. `*.tmp;*.log`), a **Name**, **Include subfolders** and **only files older than** N days. Each rule appears as a category in [Cleanup](topic:cleaner) (group *Custom rules*) with a preview before deleting. System and protected folders cannot be used.

## Disk scanning

- **Skip virtualized folders** (Store apps, Windows Sandbox, containers).
- **Fast scan of NTFS drives** – as administrator, Purgia reads the file table of the drive at once, see [Disk analyzer](topic:analyzer#fast-scan). It only reads.
- **Number of threads when scanning** – 1 is the safest. On some Windows 11 PCs intensive parallel scanning triggers a bug in the bindflt.sys driver and a blue screen; increase it only if scanning works reliably for you.

## Tools

Treat folders with only desktop.ini / Thumbs.db as empty, and the Disk analyzer's small-file grouping.

## Purgia updates

**Check for a new version at startup**, **Check now** and **What's new**. The **Update channel**: *Stable* (published releases) or *Nightly* (built automatically every night when there are new changes). Switching back to Stable offers the newest stable version, even when it is lower than the nightly one. Only a small delta package is downloaded.

**Move to Program Files** (copies installed by Setup.exe): Windows asks for permission, Purgia is installed for all users of this PC and restarts from there. Settings, logs, backups and history stay, the old program is removed. Other programs cannot change Purgia in Program Files, so it can run the [weekly defragmentation](topic:defrag) itself. Every update then asks for permission, and switching back to Stable waits until the stable version is newer.

## Recommendations

- **Check what to recommend when Purgia opens and after a cleanup** – the steps at the top of [Overview](topic:dashboard).
- **Learn from cleanups** which caches come back too fast to be worth cleaning.
- **Forget what Purgia learned** erases this memory, including the steps you put off.

## Smart monitoring and automatic cleanup

See [Background monitoring](topic:monitoring).

## Explorer

Adds **Analyze with Purgia** (folders and drives), **Uninstall with Purgia** (programs and shortcuts) and **Erase securely with Purgia** (files, folders and drives) to the context menu. On Windows 11 they are under *Show more options* (Shift+F10).

## Live log and Log

Show the live log in the bottom panel (3–15 lines). **Write the list of deleted files** and how long to keep the logs; **Open log folder**.
"""),

        new("monitoring", "Background monitoring", "\uE7F4", """
# Background monitoring and automatic cleanup

## Smart monitoring

**Monitor in the background** runs a small separate process with a tray icon, started at sign-in. It can:

- **notify** when a drive has less free space than a limit,
- **notify** when cache and temporary files exceed a size (checked every 6 hours),
- **clean the system drive automatically** when it runs low (the automatic cleanup categories, at most every 6 hours),
- **check the disks** once a day and warn when one gets worse (without administrator rights it sees NVMe drives and what Windows knows, not the counters of SATA drives),
- **put sleeping apps back to sleep** when they switch their startup items on again (see [Performance](topic:performance)),
- **clean a browser's cache after it is closed** – only the cache, never history, cookies or passwords.

Stop it from the tray icon's menu.

## Automatic cleanup

A scheduled Windows task starts Purgia **without a window** daily, weekly or monthly at the time you choose. If the PC was off at that time, it runs at the next opportunity. Set it up in [Settings](topic:settings):

- **When** – only when less than a set share of the system drive is free, only when nobody uses the PC, on battery too or not.
- **How much** – everything, or only until a set share of the drive is free. It then starts with the largest categories, so the other caches stay.
- **What** – the categories ticked in [Cleanup](topic:cleaner), or an own selection. Never the Recycle Bin, never categories with a warning, never results of the deep scan.
- **What it leaves** – caches that were full again within a week after the last cleanup, optionally caches of running applications and categories below a size. With less than 10 % of free space, small and returning caches are cleaned too.
- **Preview** shows what the scheduled run would do now and why something is left. It deletes nothing. **Run now** cleans right away, after asking, without the free-space limits.
- **Result** – an optional notification; Settings show the next run and the last runs with what each one cleaned.
- **Repair** appears in Settings when the scheduled task was deleted or disabled in Windows, or when it starts Purgia from another folder.

The same rules apply when the monitor cleans because the system drive runs low; only the schedule and the free-space limits do not.
"""),

        new("command-line", "Command line", "\uE756", """
# Command line

| Command | What it does |
|---|---|
| `Purgia.exe --analyze "C:\path"` | Opens the Disk analyzer for the folder |
| `Purgia.exe --uninstall "C:\path\program.exe"` | Starts the complete uninstall of the program the file belongs to |
| `Purgia.exe --erase "C:\path"` | Adds the file or folder to Secure erase |
| `Purgia.exe --auto-clean` | Runs the automatic cleanup without a window |
| `Purgia.exe --defrag` | Runs a quick defragmentation of all hard drives (as administrator) |
| `Purgia.exe --tray` | Starts the background monitor |
"""),

        new("faq", "Troubleshooting and FAQ", "\uE9CE", """
# Troubleshooting and FAQ

### Some files were skipped during cleaning.

They are in use by a running program. After cleaning, Purgia names the programs that held them – close them and clean again. Files in Temp younger than the age limit are skipped on purpose.

### A category is marked "admin" and cleans almost nothing.

Run Purgia as [administrator](topic:admin) – Windows folders can't be cleaned otherwise.

### Is it safe to delete everything Cleanup finds?

Yes for the **Recommended** categories – they contain cache and temporary files that programs create again. Categories with a warning (e.g. NuGet packages or the Privacy group) are not pre-selected; read their description first.

### I deleted something by mistake.

Tools put files into the Recycle Bin by default – look there first. Otherwise use [File recovery](topic:recovery) right away, and try [Previous versions](topic:previousversions).

### My PC got a blue screen while scanning.

Set **Number of threads when scanning** to 1 and keep **Skip virtualized folders** on (Settings › Disk scanning).

### Windows SmartScreen warns about Purgia.

The program is not code-signed. Click *More info › Run anyway*. You can verify the download's SHA-256 checksum against the one published in the release.

### The Explorer menu items are missing on Windows 11.

They are under *Show more options* (or Shift+F10). Turn them on in Settings › Explorer.

### Where is my data?

See the table in [How Purgia keeps your data safe](topic:safety#where-your-files-are).

### Something else is wrong.

Look at the live log and the log folder (Settings › Log). Report problems on GitHub: https://github.com/LUKICSLA/Purgia/issues
"""),
    ];

    /// <summary>The topic with this id, or the first topic</summary>
    public static HelpTopic Get(string id) => Topics.FirstOrDefault(t => t.Id == id) ?? Topics[0];
}
