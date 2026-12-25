using Purgia.Wpf.ViewModels;

namespace Purgia.Wpf.Tour;

/// <summary>What one page is for</summary>
internal sealed record TourPage(PageViewModel Page, string Purpose);

/// <summary>One stop of the tour</summary>
internal sealed record TourStep(string Title, string Text)
{
    /// <summary>Ids of highlighted elements (<see cref="TourTarget"/>)</summary>
    public string[] Targets { get; init; } = [];
    /// <summary>Highlighted in the menu and listed with their purpose</summary>
    public TourPage[] Pages { get; init; } = [];
    /// <summary>Page to open for this stop</summary>
    public PageViewModel? Show { get; init; }
}

/// <summary>Texts of the tour. Every page of the menu is explained exactly once.</summary>
internal static class TourContent
{
    public static IReadOnlyList<TourStep> Build(MainViewModel m) =>
    [
        new("Welcome to Purgia",
            (App.Settings.ShowGuide ? "Hi, I'm Purgi, your guide! " : "") + "This short tour shows how Purgia is used and what each page is for. Nothing is changed or deleted during it.\n\n" +
            "You can leave at any time and start it again from Help.") { Show = m.Dashboard },

        new("Start here: Overview",
            "Purgia checks this PC and recommends up to three steps, the most important first. The button of a step takes you to the right page.\n\n" +
            "If you don't know what to do, this is all you need.") { Targets = ["advice"], Show = m.Dashboard },

        new("Find your way in the menu",
            "Pages are in groups, a click on a group opens or closes it. If you know what you want, type it here – \"ram\", \"uninstall\" or \"deleted\" is enough.\n\n" +
            "The star next to a page adds it to your favorites at the top.") { Targets = ["search"], Show = m.Dashboard },

        new("Every page works the same way",
            "1. Find – Analyze, Search or Scan only looks around.\n" +
            "2. Review – you see what was found and tick what should go.\n" +
            "3. Confirm – only then is anything deleted or changed.\n\n" +
            "This is Cleanup, the page you will use most.") { Targets = ["page"], Show = m.Cleaner },

        new("Clean up", "Things Windows and programs left behind.")
        {
            Pages =
            [
                new(m.Cleaner, "Cache, temporary files and the Recycle Bin"),
                new(m.FreeSpace, "Say how much you need, Purgia finds the safest way"),
                new(m.Registry, "Entries that point to programs that are gone"),
                new(m.Activity, "Charts of what Purgia did on every page, day by day"),
            ],
        },
        new("Find what takes space", "When cleaning up is not enough.")
        {
            Pages =
            [
                new(m.Analyzer, "Which folders are the biggest and which grew"),
                new(m.LargeFiles, "The largest files on a drive"),
                new(m.Duplicates, "The same file or a similar photo twice"),
                new(m.DownloadsTidy, "Downloads you no longer need"),
                new(m.Compression, "Makes games and programs smaller, they keep working"),
                new(m.InstallerCache, "Forgotten installers in the Windows folder"),
                new(m.CloudFiles, "Keeps OneDrive and similar files only in the cloud"),
                new(m.FolderMover, "Moves a big folder, programs still find it"),
                new(m.EmptyFolders, "Folders with nothing inside"),
                new(m.Projects, "Build output of programming projects"),
            ],
        },
        new("Speed", "When the PC is slow to start or runs out of memory.")
        {
            Pages =
            [
                new(m.Startup, "What starts with Windows and what slows it down"),
                new(m.Performance, "Puts apps that run in the background to sleep"),
                new(m.Memory, "What uses the RAM, and freeing it"),
            ],
        },
        new("Programs and drivers", "Keep them current, or remove them completely.")
        {
            Pages =
            [
                new(m.Apps, "Uninstalls programs including what they leave behind"),
                new(m.Updates, "New versions of your programs"),
                new(m.Drivers, "New drivers and removal of old ones"),
            ],
        },
        new("Get files back", "Lost something? Use the drive as little as possible and look here soon.")
        {
            Pages =
            [
                new(m.Recovery, "Finds deleted files on disks, USB sticks and cards"),
                new(m.PreviousVersions, "Older versions of files from restore points"),
                new(m.DeletionHistory, "What was deleted, when and from where"),
                new(m.UnsavedWork, "Documents lost in a crash or closed without saving"),
            ],
        },
        new("Drives and Windows", "Care for the disks, and tools of Windows itself.")
        {
            Pages =
            [
                new(m.Health, "State, temperature and speed of the disks"),
                new(m.SurfaceScan, "Looks for bad sectors and the files on them"),
                new(m.MbrRescue, "Backs up the start of a disk and brings lost partitions back"),
                new(m.Defrag, "Puts files on hard drives back together"),
                new(m.Tools, "Deeper Windows cleanup, hibernation, restore points"),
            ],
        },
        new("Privacy", "Before you share a file or give a disk away.")
        {
            Pages =
            [
                new(m.PhotoPrivacy, "Removes the location and author from photos and documents"),
                new(m.SecureErase, "Erases files or whole disks for good – can't be undone"),
            ],
        },
        new("What is happening right now",
            "The bar at the bottom shows the running operation and its result. Cancel stops it.") { Targets = ["status"] },

        new("Rights, settings and help",
            "Some pages need administrator rights – Run as administrator restarts Purgia with them.\n\n" +
            "Settings has exclusions (folders Purgia never deletes), automatic cleanup and the background monitor.\n\n" +
            (App.Settings.ShowGuide ? "If you get lost, click me at the bottom left – I'll tell you what the page is for and where to start. " : "") +
            "Help, or F1, explains the page you are on. This tour is there too.") { Targets = ["bottom"], Show = m.Dashboard },
    ];
}
