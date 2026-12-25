using Microsoft.Win32;
using Purgia.Core.IO;
using Purgia.Core.RegistryCleaning;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

public static partial class Leftovers
{
    public sealed class Removal
    {
        public int Removed { get; set; }
        public int Failed { get; set; }
        public long Bytes { get; set; }
        public string? RegistryBackup { get; set; }
        public List<string> Errors { get; } = new();
        /// <summary>What is gone, also when the removal was cancelled</summary>
        public HashSet<Leftover> Gone { get; } = new(ReferenceEqualityComparer.Instance);

        internal void Done(Leftover item)
        {
            Removed++;
            Gone.Add(item);
            ActivityStore.Count(ActivityCounter.LeftoversRemoved);
        }
    }

    /// <summary>Why the user's exclusions keep the item; null = it may be removed</summary>
    public static string? WhyKept(Leftover item, PathFilter excluded) =>
        item.Kind is LeftoverKind.Folder or LeftoverKind.File ? excluded.WhyKept(item.Path, item.Kind == LeftoverKind.Folder) : null;

    /// <summary>Removes the selected leftovers: files to the Recycle Bin, registry backed up first</summary>
    /// <param name="into">Filled as it goes, so the caller knows what was removed before a cancel</param>
    /// <param name="excluded">Folders that are never deleted, whatever was selected</param>
    public static async Task<Removal> RemoveAsync(IReadOnlyList<Leftover> items, PathFilter excluded, Action<string>? onLine, CancellationToken ct, WipeMethod? secure = null, Removal? into = null)
    {
        var r = into ?? new Removal();

        // services and tasks first, so nothing holds the files
        foreach (var s in items.Where(i => i.Kind == LeftoverKind.Service))
        {
            ct.ThrowIfCancellationRequested();
            onLine?.Invoke($"Removing service {s.Path}");
            await Run("sc.exe", $"stop \"{s.Path}\"", ct);
            if (await Run("sc.exe", $"delete \"{s.Path}\"", ct) == 0) { r.Done(s); Log.Write($"LEFTOVER service {s.Path}"); }
            else { r.Failed++; r.Errors.Add($"Service {s.Path}: could not be removed (administrator rights needed)"); }
        }
        foreach (var task in items.Where(i => i.Kind == LeftoverKind.Task))
        {
            ct.ThrowIfCancellationRequested();
            int bar = task.Path.LastIndexOf('\\');
            var script = $"$ErrorActionPreference = 'Stop'\nUnregister-ScheduledTask -TaskPath {PowerShellRunner.Quote(task.Path[..(bar + 1)])} -TaskName {PowerShellRunner.Quote(task.Path[(bar + 1)..])} -Confirm:$false\n'OK'";
            var (code, output, err) = await PowerShellRunner.RunAsync(script, ct);
            if (code == 0 && output.Contains("OK")) { r.Done(task); Log.Write($"LEFTOVER task {task.Path}"); }
            else { r.Failed++; r.Errors.Add($"Task {task.Path}: {err.Trim()}"); }
        }

        // registry: backup, then delete
        var reg = items.Where(i => i.Kind is LeftoverKind.RegistryKey or LeftoverKind.RegistryValue).ToList();
        if (reg.Count > 0 && OperatingSystem.IsWindows())
        {
            onLine?.Invoke("Backing up the registry");
            var backed = RegistryCleaner.BackupKeys(reg.Select(i => i.Path), r.Errors, out var file);
            r.RegistryBackup = file;
            foreach (var item in reg)
            {
                ct.ThrowIfCancellationRequested();
                if (!backed.Contains(item.Path)) { r.Failed++; continue; }
                try
                {
                    int sep = item.Path.IndexOf('\\');
                    var hive = item.Path.StartsWith("HKCU", StringComparison.OrdinalIgnoreCase) ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
                    using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                    var path = item.Path[(sep + 1)..];
                    if (item.Kind == LeftoverKind.RegistryKey)
                    {
                        int last = path.LastIndexOf('\\');
                        using var parent = baseKey.OpenSubKey(path[..last], writable: true) ?? throw new IOException("The parent key does not exist.");
                        parent.DeleteSubKeyTree(path[(last + 1)..], throwOnMissingSubKey: false);
                    }
                    else
                    {
                        using var k = baseKey.OpenSubKey(path, writable: true) ?? throw new IOException("The key does not exist.");
                        k.DeleteValue(item.ValueName!, throwOnMissingValue: false);
                    }
                    r.Done(item);
                    Log.Write($"LEFTOVER reg {item.Path}{(item.ValueName is null ? "" : " :: " + item.ValueName)}");
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
                {
                    r.Failed++;
                    r.Errors.Add($"{item.Path}: {ex.Message}");
                }
            }
        }

        // files and folders to the Recycle Bin, one by one so one locked item does not stop the rest
        foreach (var f in items.Where(i => i.Kind is LeftoverKind.Folder or LeftoverKind.File))
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(f.Path) && !Directory.Exists(f.Path)) continue;
            if (WhyKept(f, excluded) is { } kept)
            {
                r.Failed++;
                r.Errors.Add($"{f.Path}: {kept}");
                continue;
            }
            string? error = null;
            if (secure is not null)
            {
                onLine?.Invoke($"Overwriting: {f.Path}");
                var wr = await Task.Run(() => Directory.Exists(f.Path) ? Wiper.WipeFolder(f.Path, secure, null, ct, checkSafety: false)
                    : Wiper.WipeFile(f.Path, secure, null, ct, out var we, checkSafety: false) ? new WipeResult() : new WipeResult { Failed = 1, Errors = { we ?? f.Path } }, ct);
                error = wr.Errors.FirstOrDefault();
            }
            else onLine?.Invoke($"Moving to the Recycle Bin: {f.Path}");
            if ((secure is not null || Deleter.SendToRecycleBin(new[] { f.Path }, out error)) && !File.Exists(f.Path) && !Directory.Exists(f.Path))
            {
                r.Done(f);
                r.Bytes += f.Size;
                RemoveEmptyParent(f.Path);
            }
            else
            {
                r.Failed++;
                r.Errors.Add($"{f.Path}: {error ?? "in use or access denied"}");
            }
        }
        Log.Flush();
        return r;
    }

    /// <summary>An empty publisher folder left after its only program is removed</summary>
    private static void RemoveEmptyParent(string path)
    {
        var parent = System.IO.Path.GetDirectoryName(path);
        if (parent is null) return;
        var roots = DefaultRoots().Select(x => SafeNormalize(x.Path)).ToList();
        if (!roots.Any(x => PathSafety.IsSameOrUnder(parent, x) && !SamePath(parent, x)) || PathSafety.IsProtectedDirectory(parent)) return;
        try
        {
            if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any())
            {
                Directory.Delete(parent);
                Log.Write($"LEFTOVER empty {parent}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static async Task<int> Run(string file, string args, CancellationToken ct)
    {
        try { return (await ProcessRunner.RunAsync(file, args, ct, killOnCancel: false)).Code; }
        catch (System.ComponentModel.Win32Exception) { return -1; }
    }
}
