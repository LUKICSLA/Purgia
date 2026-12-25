namespace Purgia.Wpf.Help;

internal static partial class HelpContent
{
    private static HelpTopic[] SystemTopics =>
    [
        new("activity", "Activity", "\uE9D2", """
# Activity

What Purgia did on this PC, as numbers and charts: from deleted files and freed space to recovered files, erased data, defragmentation, memory, programs and drivers.

1. Choose the period at the top right – 7, 30 or 90 days, or 12 months.
2. Choose an area, for example **Recovery** or **Disks and Windows**. **Overview** has the most common numbers.
3. Click a number to see it in the big chart. Point at a column to see the date and the exact value.
4. **Day by day** below the chart lists what was done each day in that area, in **Overview** in all of them.

Point at a number to see what exactly it counts.

- Work done by [automatic cleanup and the monitor](topic:monitoring) is counted too.
- **Space freed** counts files in the Recycle Bin only when Purgia empties it, because until then they still take up space. Emptying it does not count them as deleted files again.
- **Files checked** counts every file a scan has looked at. The same file is counted again in the next scan.
- **Saved by compression** and **Left only in the cloud** are not part of **Space freed**.
- The weekly defragmentation runs under the account of Windows, so it is not counted.
- Days from before Purgia counted something are filled in from its log. The log does not know everything, so those days may show less.
- Only numbers are stored, without names of files, programs or drives, also for [Secure erase](topic:secureerase). They stay on this PC for about a year.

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

**Wake up** restores every item exactly as it was, delayed services included. **Cancel** while an app is being put to sleep switches back on what was already off, and so does closing Purgia. Nothing is uninstalled.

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
2. Click **Clean RAM**, **Optimize for speed** or [Deep clean](topic:memory#deep-cleaning). This only prepares a selection - nothing is cleaned yet. Right after you open the page, Purgia first watches the programs for a few seconds to find the idle ones.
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
    ];
}
