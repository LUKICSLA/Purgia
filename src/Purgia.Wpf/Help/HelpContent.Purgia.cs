namespace Purgia.Wpf.Help;

internal static partial class HelpContent
{
    private static HelpTopic[] PurgiaTopics =>
    [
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

Open **Settings** at the bottom left. **Save** applies the changes, **Defaults** sets everything back except your exclusions, cleanup rules, chosen categories and the update channel; it applies after **Save** too.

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

**Check for a new version at startup**, **Check now** and **What's new**. The **Update channel**: *Stable* (published releases) or *Nightly* (built automatically every night when there are new changes). Switching back to Stable offers the newest stable version, even when it is lower than the nightly one. Only a small delta package is downloaded. When something is in progress, Purgia asks before it restarts; in Program Files the update waits until it is finished.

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
}
