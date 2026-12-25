// Core smoke tests (also run outside Windows). Every area has its own file; a new group of checks is added to the list below
using Purgia.Core.Defrag;
using Purgia.Core.IO;
using Purgia.Core.Util;

// for tools/test-install.ps1: writes the weekly task of a Purgia.exe as the app would create it
if (args is ["--defrag-task", var taskExe, var taskFile])
{
    File.WriteAllText(taskFile, ScheduledDefrag.PurgiaTaskXml(taskExe), System.Text.Encoding.Unicode);
    return 0;
}

// for tools/test-mbr.ps1
if (args is ["--mbr-disk", var mbrDisk]) return await MbrTests.OnVirtualDiskAsync(int.Parse(mbrDisk));

Action[] groups =
[
    FilesTests.Links,
    FilesTests.PathProtection,
    CleaningTests.Cleanup,
    FilesTests.Duplicates,
    FilesTests.EmptyFolders,
    FilesTests.ProjectFolders,
    FilesTests.AnalyzerAndLargeFiles,
    FilesTests.SkippedFolders,
    CleaningTests.LiveLogAndQuickCheck,
    SystemTests.Tools,
    SystemTests.UpdatesAndTasks,
    DiskTests.DefragmentationAndSecureDelete,
    SystemTests.Registry,
    PhotoTests.SimilarPhotos,
    SystemTests.HealthScore,
    CleaningTests.CustomRules,
    RecoveryTests.Shadows,
    RecoveryTests.LinksHistoryForecast,
    SpeedTests.SameAnswers,
    CleaningTests.CountingAndSettings,
    AppTests.Activity,
    PlanningTests.FreeUpSpace,
    SpeedTests.NtfsScan,
    CleaningTests.Automatic,
    AppTests.OlderData,
    PlanningTests.Recommendations,
    CarvingTests.Formats,
    CarvingTests.UnknownVariants,
    RecoveryTests.UnsavedWorkAndImaging,
    DriverTests.DriverUpdates,
    FilesTests.MoveAndCompress,
    PhotoTests.RepairTidyPrivacy,
    DocumentTests.Unusual,
    FilesTests.UnfinishedWork,
    AppTests.OtherFixes,
    RecoveryTests.DiskStructures,
    CarvingTests.DamagedAndOtherTypes,
    RecoveryTests.DamagedRecords,
    RecoveryTests.EmojiAndFolders,
    DocumentTests.Signed,
    DocumentTests.Leftovers,
    DiskTests.WipeResults,
    JobTests.Recovery,
    JobTests.FilterAndPreview,
    JobTests.EraseAndMemory,
    UtilTests.Run,
    SystemTests.AppSleeping,
    () => UninstallTests.NamesAndLeftovers().GetAwaiter().GetResult(),
    UninstallTests.Extras,
    AppTests.TimeLeftText,
    DiskTests.SecureErase,
    DiskTests.CloudFilesAndFreeMap,
    DocumentTests.Metadata,
    DriverTests.DriverStore,
    CleaningTests.Deep,
    SafeguardTests.Run,
    SystemTests.Memory,
    DiskTests.Surface,
    MbrTests.States,
    MbrTests.Repair,
    MbrTests.Backups,
    MbrTests.Safety,
];

Log.Enabled = false;
Directory.CreateDirectory(TestKit.Root);
MoveJournal.Folder = TestKit.P("moves");
try
{
    foreach (var group in groups)
    {
        try { group(); }
        catch (Exception ex) { TestKit.Check(false, "EXCEPTION: " + ex); } // the other groups still run
    }
}
finally
{
    try { Directory.Delete(TestKit.Root, true); } catch { }
}

Console.WriteLine($"\n{TestKit.Passed} OK, {TestKit.Failed} FAIL");
return TestKit.Failed == 0 ? 0 : 1;
