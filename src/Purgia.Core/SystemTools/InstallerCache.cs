using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>A .msi / .msp file in C:\Windows\Installer that no installed product or patch refers to</summary>
public sealed class InstallerOrphan
{
    public required string Path { get; init; }
    public required long Size { get; init; }
    public required DateTime Modified { get; init; }
    public bool IsPatch => System.IO.Path.GetExtension(Path).Equals(".msp", StringComparison.OrdinalIgnoreCase);
    /// <summary>Title / subject / author from the file's summary information, for the user to recognize it</summary>
    public string Product { get; init; } = "";
    public string Author { get; init; } = "";
    /// <summary>Adobe products are known to re-use patch files Windows does not list - left unticked by default</summary>
    public bool Caution => Author.Contains("Adobe", StringComparison.OrdinalIgnoreCase) || Product.Contains("Adobe", StringComparison.OrdinalIgnoreCase);
}

public sealed class InstallerScan
{
    public List<InstallerOrphan> Orphans { get; } = new();
    public int Products, Patches, FilesInFolder, Referenced, SkippedRecent;
    public long ReferencedBytes;
}

/// <summary>
/// Orphaned Windows Installer files. Windows keeps a copy of every installed .msi and .msp in C:\Windows\Installer;
/// after uninstalls and superseded updates some of them are no longer referenced by anything and only take space.
/// A file counts as orphaned only when neither the Windows Installer API nor the registry lists it, and the scan stops
/// with an error rather than guessing when the list of installed products can't be read. Files are moved to a backup
/// folder (with a manifest, so they can be put back) or deleted after confirmation. Needs administrator rights
/// </summary>
public static class InstallerCache
{
    public const string ManifestName = "purgia-installer-backup.json";

    private const uint ContextAll = 7;          // MSIINSTALLCONTEXT_USERMANAGED | USERUNMANAGED | MACHINE
    private const uint PatchStateAll = 15;      // MSIPATCHSTATE_ALL
    private const uint Success = 0, MoreData = 234, NoMoreItems = 259;
    private const string AllUsers = "s-1-1-0";

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiEnumProductsEx(string? productCode, string? userSid, uint context, uint index,
        StringBuilder installedProductCode, out uint installedContext, StringBuilder sid, ref uint sidLength);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetProductInfoEx(string productCode, string? userSid, uint context, string property,
        StringBuilder value, ref uint valueLength);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiEnumPatchesEx(string? productCode, string? userSid, uint context, uint filter, uint index,
        StringBuilder patchCode, StringBuilder targetProductCode, out uint targetContext, StringBuilder targetSid, ref uint targetSidLength);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetPatchInfoEx(string patchCode, string productCode, string? userSid, uint context, string property,
        StringBuilder value, ref uint valueLength);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiGetSummaryInformation(IntPtr database, string path, uint updateCount, out IntPtr summaryInfo);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    private static extern uint MsiSummaryInfoGetProperty(IntPtr summaryInfo, uint property, out uint dataType, out int intValue,
        ref long fileTime, StringBuilder? value, ref uint valueLength);

    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(IntPtr handle);

    public static string Folder => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer");

    /// <summary>A Windows Installer operation is running right now (then nothing should be touched)</summary>
    public static bool InstallRunning()
    {
        var ps = Process.GetProcessesByName("msiexec");
        // the Windows Installer service itself runs as one msiexec; a second one means an install or uninstall is running
        bool running = ps.Length > 1;
        foreach (var p in ps) p.Dispose();
        return running;
    }

    public static InstallerScan Scan(CancellationToken ct)
    {
        var scan = new InstallerScan();
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectFromApi(referenced, scan, ct);
        CollectFromRegistry(referenced);

        var folder = Folder;
        if (!Directory.Exists(folder)) return scan;
        var recent = DateTime.Now.AddDays(-2);
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            ct.ThrowIfCancellationRequested();
            var ext = System.IO.Path.GetExtension(path);
            if (!ext.Equals(".msi", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".msp", StringComparison.OrdinalIgnoreCase)) continue;
            scan.FilesInFolder++;
            var fi = new FileInfo(path);
            if (referenced.Contains(System.IO.Path.GetFileName(path)))
            {
                scan.Referenced++;
                scan.ReferencedBytes += fi.Length;
                continue;
            }
            if (fi.LastWriteTime > recent) { scan.SkippedRecent++; continue; } // may belong to an install that is not finished
            var (title, subject, author) = Summary(path);
            scan.Orphans.Add(new InstallerOrphan
            {
                Path = fi.FullName, Size = fi.Length, Modified = fi.LastWriteTime,
                Product = !string.IsNullOrWhiteSpace(subject) ? subject : title, Author = author,
            });
        }
        return scan;
    }

    /// <summary>Every LocalPackage of every product and patch for all users; throws when the list can't be read</summary>
    private static void CollectFromApi(HashSet<string> referenced, InstallerScan scan, CancellationToken ct)
    {
        var code = new StringBuilder(39);
        var sid = new StringBuilder(256);
        for (uint i = 0; ; i++)
        {
            ct.ThrowIfCancellationRequested();
            uint sidLen = (uint)sid.Capacity;
            uint r = MsiEnumProductsEx(null, AllUsers, ContextAll, i, code, out var ctx, sid, ref sidLen);
            if (r == NoMoreItems) break;
            if (r == MoreData) { sid.EnsureCapacity((int)sidLen + 1); i--; continue; }
            if (r != Success) throw new InvalidOperationException($"The list of installed programs could not be read (Windows Installer error {r}). Nothing was marked as orphaned.");
            scan.Products++;
            var user = ctx == 4 ? null : sid.ToString(); // machine context: no SID
            if (ProductInfo(code.ToString(), user, ctx, "LocalPackage") is { } pkg) referenced.Add(System.IO.Path.GetFileName(pkg));
        }

        var patch = new StringBuilder(39);
        var target = new StringBuilder(39);
        for (uint i = 0; ; i++)
        {
            ct.ThrowIfCancellationRequested();
            uint sidLen = (uint)sid.Capacity;
            uint r = MsiEnumPatchesEx(null, AllUsers, ContextAll, PatchStateAll, i, patch, target, out var ctx, sid, ref sidLen);
            if (r == NoMoreItems) break;
            if (r == MoreData) { sid.EnsureCapacity((int)sidLen + 1); i--; continue; }
            if (r != Success) throw new InvalidOperationException($"The list of installed updates could not be read (Windows Installer error {r}). Nothing was marked as orphaned.");
            scan.Patches++;
            var user = ctx == 4 ? null : sid.ToString();
            if (PatchInfo(patch.ToString(), target.ToString(), user, ctx, "LocalPackage") is { } pkg) referenced.Add(System.IO.Path.GetFileName(pkg));
        }
    }

    private static string? ProductInfo(string product, string? user, uint ctx, string property)
    {
        uint len = 260;
        var sb = new StringBuilder((int)len);
        uint r = MsiGetProductInfoEx(product, user, ctx, property, sb, ref len);
        if (r == MoreData) { sb = new StringBuilder((int)++len); r = MsiGetProductInfoEx(product, user, ctx, property, sb, ref len); }
        return r == Success && sb.Length > 0 ? sb.ToString() : null;
    }

    private static string? PatchInfo(string patch, string product, string? user, uint ctx, string property)
    {
        uint len = 260;
        var sb = new StringBuilder((int)len);
        uint r = MsiGetPatchInfoEx(patch, product, user, ctx, property, sb, ref len);
        if (r == MoreData) { sb = new StringBuilder((int)++len); r = MsiGetPatchInfoEx(patch, product, user, ctx, property, sb, ref len); }
        return r == Success && sb.Length > 0 ? sb.ToString() : null;
    }

    /// <summary>Second source: LocalPackage values under Installer\UserData (products and patches of every user)</summary>
    private static void CollectFromRegistry(HashSet<string> referenced)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var userData = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData");
            if (userData is null) return;
            foreach (var user in userData.GetSubKeyNames())
            {
                foreach (var (sub, valueKey) in new[] { ("Products", "InstallProperties"), ("Patches", "") })
                {
                    using var list = userData.OpenSubKey($@"{user}\{sub}");
                    if (list is null) continue;
                    foreach (var id in list.GetSubKeyNames())
                    {
                        using var k = list.OpenSubKey(valueKey.Length == 0 ? id : $@"{id}\{valueKey}");
                        if (k?.GetValue("LocalPackage") is string pkg && pkg.Length > 0) referenced.Add(System.IO.Path.GetFileName(pkg));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    private static (string Title, string Subject, string Author) Summary(string path)
    {
        if (MsiGetSummaryInformation(IntPtr.Zero, path, 0, out var h) != Success) return ("", "", "");
        try { return (Prop(h, 2), Prop(h, 3), Prop(h, 4)); }
        finally { MsiCloseHandle(h); }
    }

    private static string Prop(IntPtr h, uint property)
    {
        long ft = 0;
        uint len = 512;
        var sb = new StringBuilder((int)len);
        uint r = MsiSummaryInfoGetProperty(h, property, out _, out _, ref ft, sb, ref len);
        if (r == MoreData) { sb = new StringBuilder((int)++len); r = MsiSummaryInfoGetProperty(h, property, out _, out _, ref ft, sb, ref len); }
        return r == Success ? sb.ToString().Trim() : "";
    }

    // ------------------------------------------------------------ move / restore / delete

    private sealed record Manifest(string Source, DateTime Created, List<string> Files);

    /// <summary>The file is still an unreferenced .msi / .msp directly in the Installer folder (checked again right before touching it)</summary>
    private static bool IsSafeTarget(string path)
    {
        var dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        var ext = System.IO.Path.GetExtension(path);
        return string.Equals(dir, System.IO.Path.GetFullPath(Folder), StringComparison.OrdinalIgnoreCase)
               && (ext.Equals(".msi", StringComparison.OrdinalIgnoreCase) || ext.Equals(".msp", StringComparison.OrdinalIgnoreCase))
               && File.Exists(path);
    }

    /// <summary>What Purgia moved away, by content. Only administrators can write here, unlike to the backup folder:
    /// a changed file would get administrator rights as soon as Windows repairs or removes the program</summary>
    private const string KnownKey = @"SOFTWARE\Purgia\InstallerBackup";

    private static void Remember(string name, string hash)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var k = hklm.CreateSubKey(KnownKey);
        k.SetValue(hash, name);
    }

    private static bool IsKnown(string name, string hash)
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var k = hklm.OpenSubKey(KnownKey);
        return name.Equals(k?.GetValue(hash) as string, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInstallerName(string name) => name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0 && System.IO.Path.GetFileName(name) == name
        && System.IO.Path.GetExtension(name).ToLowerInvariant() is ".msi" or ".msp";

    /// <summary>Moves the files into a new dated subfolder of <paramref name="backupRoot"/> with a manifest; returns that folder and the bytes moved</summary>
    public static (string Folder, long Bytes, List<string> Errors) MoveToBackup(IReadOnlyList<InstallerOrphan> files, string backupRoot, CancellationToken ct)
    {
        var target = System.IO.Path.Combine(backupRoot, $"Purgia Installer backup {DateTime.Now:yyyy-MM-dd HHmmss}");
        Directory.CreateDirectory(target);
        var moved = new List<string>();
        var errors = new List<string>();
        long bytes = 0;
        Log.Write($"=== Installer cache: moving {files.Count} files to {target}");
        try
        {
            foreach (var f in files)
            {
                if (ct.IsCancellationRequested) break;
                if (!IsSafeTarget(f.Path)) { errors.Add($"{System.IO.Path.GetFileName(f.Path)}: not in the Installer folder any more, skipped"); continue; }
                try
                {
                    using (var content = File.OpenRead(f.Path)) Remember(System.IO.Path.GetFileName(f.Path), Convert.ToHexString(SHA256.HashData(content)));
                    File.Move(f.Path, System.IO.Path.Combine(target, System.IO.Path.GetFileName(f.Path)));
                    moved.Add(System.IO.Path.GetFileName(f.Path));
                    bytes += f.Size;
                    Log.Write("MOVED " + f.Path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"{System.IO.Path.GetFileName(f.Path)}: {ex.Message}"); }
            }
        }
        finally
        {
            // the manifest is written even after an error, so every moved file can be restored
            File.WriteAllText(System.IO.Path.Combine(target, ManifestName),
                JsonSerializer.Serialize(new Manifest(Folder, DateTime.Now, moved), new JsonSerializerOptions { WriteIndented = true }));
            Log.Flush();
        }
        return (target, bytes, errors);
    }

    /// <summary>Puts the files listed in a backup manifest back into the Installer folder (never overwrites)</summary>
    /// <param name="trustUnknown">Also files Purgia cannot recognize (backups made by older versions, or on another Windows)</param>
    /// <returns>Unknown = files that were left in the backup only because Purgia does not recognize them</returns>
    public static (int Restored, List<string> Errors, List<string> Unknown) Restore(string backupFolder, bool trustUnknown = false)
    {
        var unknown = new List<string>();
        var errors = new List<string>();
        var manifestPath = System.IO.Path.Combine(backupFolder, ManifestName);
        if (!File.Exists(manifestPath)) return (0, new List<string> { "This folder is not a Purgia Installer backup (the manifest is missing)." }, unknown);
        var m = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath));
        if (m is null) return (0, new List<string> { "The backup manifest can't be read." }, unknown);
        int restored = 0;
        foreach (var name in m.Files)
        {
            if (!IsInstallerName(name)) { errors.Add($"{name}: invalid name, skipped"); continue; }
            var src = System.IO.Path.Combine(backupFolder, name);
            var dst = System.IO.Path.Combine(Folder, name);
            try
            {
                if (!File.Exists(src)) { errors.Add($"{name}: not in the backup folder"); continue; }
                if (File.Exists(dst)) { errors.Add($"{name}: already in the Installer folder, left in the backup"); continue; }
                using (var from = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read)) // nobody can change it between the check and the copy
                {
                    if (!trustUnknown && !IsKnown(name, Convert.ToHexString(SHA256.HashData(from)))) { unknown.Add(name); continue; }
                    from.Position = 0;
                    try
                    {
                        using var to = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        from.CopyTo(to);
                    }
                    catch (IOException) { try { File.Delete(dst); } catch (IOException) { } throw; } // the drive is full
                    File.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(src));
                }
                File.Delete(src);
                restored++;
                Log.Write("RESTORED " + dst);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"{name}: {ex.Message}"); }
        }
        Log.Flush();
        return (restored, errors, unknown);
    }

    /// <summary>Deletes the files permanently</summary>
    public static (long Bytes, List<string> Errors) Delete(IReadOnlyList<InstallerOrphan> files, CancellationToken ct)
    {
        var errors = new List<string>();
        long bytes = 0;
        Log.Write($"=== Installer cache: deleting {files.Count} files permanently");
        foreach (var f in files)
        {
            if (ct.IsCancellationRequested) break;
            if (!IsSafeTarget(f.Path)) { errors.Add($"{System.IO.Path.GetFileName(f.Path)}: not in the Installer folder any more, skipped"); continue; }
            try
            {
                File.Delete(f.Path);
                bytes += f.Size;
                Log.Write("DELETED " + f.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"{System.IO.Path.GetFileName(f.Path)}: {ex.Message}"); }
        }
        Log.Flush();
        return (bytes, errors);
    }
}
