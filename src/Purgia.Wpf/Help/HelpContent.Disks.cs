namespace Purgia.Wpf.Help;

internal static partial class HelpContent
{
    private static HelpTopic[] DisksTopics =>
    [
        new("defrag", "Defragmentation", "\uEDA2", """
# Defragmentation

Puts the pieces of fragmented files back together, so a hard drive reads them faster. Works on **NTFS, FAT32 and exFAT**, also external drives (the Windows optimizer doesn't support exFAT at all).

1. **Analyze fragmentation** draws the **Disk map** (used space, free space, fragmented files in red) and lists the most fragmented files.
2. **Defragment selected** for single files, **Analyze folder…** for one folder, or **Defragment drive** for the whole drive.

The whole drive can be defragmented **quickly** (files with 5 or more fragments up to 1 GB) or **fully** – a full run also consolidates free space into one large block and can move large files to the end of the drive, so the fast start of a hard drive stays for files used often.

**Weekly defragmentation of hard drives while the PC is idle** schedules it automatically; SSDs are skipped. Purgia installed in Program Files does it itself (NTFS, FAT32 and exFAT). Other copies schedule the Windows optimizer (NTFS and FAT32): in your user folder any program could replace Purgia and get administrator rights through the task. See [Settings](topic:settings#purgia-updates) for the move to Program Files.

> [!IMPORTANT]
> **SSDs don't need defragmentation** – it only wears them. For SSDs use **Optimize drive** (TRIM). Purgia detects SSDs.

> [!NOTE]
> Moved files overwrite free space, so [recover deleted files](topic:recovery) **before** you defragment. Restore points need more space while files are moved: Windows may delete the older ones, and with them the [previous versions](topic:previousversions) of files. Purgia tells you before it starts if the drive has any.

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

> Files in a **OneDrive**, Dropbox or iCloud folder are overwritten when they are downloaded to this PC. Online-only files have no content here, so they are only deleted; Purgia tells you how many. The deletion syncs like any other, and the cloud usually keeps the file in its own recycle bin – empty that one on its website.

## Method

From one pass of pseudorandom data or **NIST SP 800-88 Clear** (enough for modern drives) to standards like DoD 5220.22-M or Gutmann (35 passes). Random passes come from AES-256, so the last pass can be read back and verified.

Methods with **verified** in the brackets read the last pass back. Each of them is also offered without it: the same passes, no read-back. It is faster, but Purgia cannot tell whether the drive really stored everything, so choose the verified one if you need to follow the standard.

**TRIM afterwards** is recommended on SSDs.

> [!CAUTION]
> Erased data **cannot be recovered** by anyone – not by Purgia, not by a recovery lab. Files and free space need a confirmation tick; a partition or disk must be typed (the drive letter or `ERASE <number>`), and every erase ends with a last confirmation.

Folders excluded in [Settings](topic:settings) are not erased, and neither is a folder that contains one. If you cancel, Purgia says what was erased and which file it stopped in; that file is probably damaged.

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
- **Repair (chkdsk /r)** repairs the file system, reads every sector, marks the bad ones so they are never used again and moves readable data away from them. The drive is dismounted first (save open files on it). The Windows drive is repaired at the next restart. **Cancel** only stops waiting: chkdsk finishes the repair in the background, so do not disconnect the drive.

chkdsk works on NTFS, FAT and exFAT. ReFS repairs itself; Linux and Mac file systems are repaired with their own tools (`e2fsck -c`, `xfs_repair`, Disk Utility First Aid).

> [!TIP]
> Bad sectors on an **SSD** are a serious sign: its controller hides worn cells by itself, so read errors appear only when spare cells run out. Check [Disk health](topic:health) and plan a replacement.
"""),

        new("mbrrescue", "MBR rescue", "\uE90F", """
# MBR rescue

> [!CAUTION]
> **NEW BETA FEATURE: YOU CAN LOSE DATA.** Few people have tried it yet. A wrong change can make every file on the disk inaccessible. Copy the files you need to another disk **before** you change anything, for example with **Lost partitions…** in [File recovery](topic:recovery#more-tools). If the disk is failing, save a drive image and don't write to it.

Backs up the first sector of a disk (the **MBR**), puts it back and repairs a lost partition table. When the MBR is damaged, the files are usually still there, but Windows shows the disk as empty or wants to initialize it.

1. Pick the **disk** at the top right. Purgia reads its first sector and says what is wrong.
2. Do you have a backup? Click **Restore from backup…**.
3. Otherwise click **Repair** if it is available, or **Search for partitions**, tick those you know and click **Write to the partition table…**.
4. Check the new table in the question before you confirm.

It needs [administrator rights](topic:admin).

## What is written

Only the first sector. Right before that, Purgia checks that it is still the same disk, that the sector did not change and that no working partition would disappear. The old sector is saved first (**Open automatic backups**), and the new one is read back. Purgia compares checksums (SHA-256) of the old sector with its backup, and of the new sector with what is on the disk. If the backup does not match, nothing is written. To undo a change, restore that file.

## Which disks

- **The disk Windows runs from** can only be backed up. Purgia never writes to it.
- **GPT disks** (most disks of newer PCs) have their partitions elsewhere and the MBR only protects them. Purgia can write this protective MBR again. It does not repair the GPT itself.
- **USB sticks without a partition table** are normal. Purgia recognizes them and leaves them alone.
- **Dynamic disks** can only be backed up and restored.

## What the search finds

NTFS, FAT and exFAT partitions, also logical ones. It does not find Linux, Mac or BitLocker partitions. The new table keeps them only when the damaged one still points to them. Partitions from the time before the disk was divided again can appear too, that is why nothing is ticked for you. An MBR has room for four partitions and reaches up to 2 TB.

## When the PC does not start

Purgia brings partitions back, not the startup of Windows. Connect the disk to another PC and repair the table there. Then start the first PC from a Windows installation USB, open **Repair your computer**, Command Prompt, and run `bootrec /fixmbr` and `bootrec /rebuildbcd`. This is for PCs that start the old way (BIOS); on newer ones (UEFI) use **Startup Repair** instead.

## Backups

**Back up MBR…** saves a small file and compares its checksum with the MBR on the disk. Keep it on another disk or a USB stick. It belongs to one disk and only to its present partitions, so make a new one after you change them. It also holds the code that starts a PC from the disk, so never restore a file from somebody else.
"""),
    ];
}
