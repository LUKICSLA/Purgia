namespace Purgia.Wpf.Help;

internal static partial class HelpContent
{
    private static HelpTopic[] CleaningTopics =>
    [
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

An entry is reported only when Purgia can **prove** that its target does not exist on a connected local drive – entries pointing to network or removable drives are left alone. Right before the fix it checks again and skips what works again.

## Backups

Every fix first creates a `.reg` file with the state before the change. On the **Backups** tab, **Restore backup** puts it back with one click; **Open folder** shows the files. Uninstall leftovers removed on the [Applications](topic:apps) page are backed up here too.

> [!NOTE]
> Cleaning the registry does not make Windows noticeably faster – it removes clutter and broken references. Entries under HKLM need [administrator rights](topic:admin).
"""),
    ];
}
