using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Purgia.Core.SystemTools;
using Purgia.Core.Util;

namespace Purgia.Core.IO;

public static partial class Wiper
{
    /// <summary>Why a drive letter must not be erased (Windows, page file, Purgia itself), or null</summary>
    public static string? VolumeRefusal(char letter)
    {
        var root = $"{char.ToUpperInvariant(letter)}:\\";
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.Length > 0 && windows.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "Windows runs from this drive.";
        var exe = Environment.ProcessPath ?? "";
        if (exe.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "Purgia runs from this drive.";
        foreach (var f in new[] { "pagefile.sys", "swapfile.sys", "hiberfil.sys" })
            if (File.Exists(Path.Combine(root, f))) return $"Windows uses {f} on this drive.";
        return null;
    }

    /// <summary>Tells one volume from another that got the same letter; empty = cannot be read</summary>
    public static string VolumeId(char letter)
    {
        var root = $"{char.ToUpperInvariant(letter)}:\\";
        if (!OperatingSystem.IsWindows() || !Native.GetVolumeInformation(root, null, 0, out uint serial, out _, out _, null, 0)) return "";
        try { var d = new DriveInfo(root); return $"{serial:X8} {d.DriveFormat} {d.TotalSize}"; }
        catch (Exception ex) when (SafeWalker.IsIoNoise(ex)) { return ""; }
    }

    /// <summary>Overwrites a whole partition; it is left without a file system (format it afterwards)</summary>
    /// <param name="id">What <see cref="VolumeId"/> said when the user chose the partition</param>
    public static bool WipeVolume(char letter, string id, WipeMethod m, WipeProgress? p, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (VolumeRefusal(letter) is { } why) throw new InvalidOperationException(why);
        if (id.Length == 0 || VolumeId(letter) != id)
            throw new InvalidOperationException($"{letter}: is not the partition you chose any more - drives were changed in the meantime. Nothing was erased, choose the partition again.");
        using var h = Native.OpenDevice($@"\\.\{char.ToUpperInvariant(letter)}:");
        if (!Native.Fsctl(h, Native.FSCTL_LOCK_VOLUME))
            throw new IOException("The drive is in use - close every program and window that uses it, then try again.");
        try
        {
            Native.Fsctl(h, Native.FSCTL_DISMOUNT_VOLUME);
            Native.Fsctl(h, Native.FSCTL_ALLOW_EXTENDED_DASD_IO);
            long length = Native.DeviceLength(h);
            Log.Write($"WIPE partition {letter}: {length} B, {m.Display}");
            bool ok = WipeDevice(h, length, m, p, ct);
            CountDrive(length);
            return ok;
        }
        finally { Native.Fsctl(h, Native.FSCTL_UNLOCK_VOLUME); }
    }

    private static bool WipeDevice(SafeFileHandle h, long length, WipeMethod m, WipeProgress? p, CancellationToken ct)
    {
        if (p is not null) p.Total = Planned(length, m);
        // whole-device regions; sector aligned because length and chunk are multiples of 4096 (the tail is written in 512-byte steps)
        long aligned = length / 4096 * 4096;
        var regions = new List<(long, long)> { (0, aligned) };
        if (length > aligned) regions.Add((aligned, length - aligned));
        return Overwrite(
            (pos, b, n) => RandomAccess.Write(h, b.AsSpan(0, n), pos),
            (pos, b, n) => RandomAccess.Read(h, b.AsSpan(0, n), pos),
            () => Native.FlushFileBuffers(h), regions, m, p, ct);
    }

    public sealed record DiskInfo(int Number, string Name, long Size, string Bus, bool IsSystem, bool IsBoot, string Media, List<string> Letters, string Serial = "")
    {
        /// <summary>The same physical disk with the same drive letters; Windows gives the number of a removed disk to another one</summary>
        public bool IsSameAs(DiskInfo o) => Number == o.Number && Name == o.Name && Size == o.Size && Bus == o.Bus && Serial == o.Serial
                                            && Letters.Order().SequenceEqual(o.Letters.Order());

        public string Display => $"Disk {Number}: {Name} ({ByteSize.Format(Size)}{(Media.Length > 0 && Media != "Unspecified" ? ", " + Media : "")}{(Bus.Length > 0 ? ", " + Bus : "")})" +
                                 (Letters.Count > 0 ? " - " + string.Join(", ", Letters.Select(l => l + ":")) : "");
        public bool IsSsd => Media.Equals("SSD", StringComparison.OrdinalIgnoreCase) || Bus.Equals("NVMe", StringComparison.OrdinalIgnoreCase);
    }

    private const string DisksScript = """
        $ErrorActionPreference = 'SilentlyContinue'
        $pds = @(Get-PhysicalDisk)
        $list = Get-Disk | ForEach-Object {
          $d = $_
          $pd = $pds | Where-Object { [string]$_.DeviceId -eq [string]$d.Number } | Select-Object -First 1
          [pscustomobject]@{
            Number = [int]$d.Number; Name = [string]$d.FriendlyName; Size = [int64]$d.Size; Bus = [string]$d.BusType
            IsSystem = [bool]$d.IsSystem; IsBoot = [bool]$d.IsBoot; Media = [string]$pd.MediaType
            Serial = "$($d.SerialNumber) $($d.UniqueId)".Trim()
            Letters = @(Get-Partition -DiskNumber $d.Number | Where-Object { $_.DriveLetter } | ForEach-Object { [string]$_.DriveLetter })
          }
        }
        ConvertTo-Json -InputObject @($list) -Compress -Depth 3
        """;

    public static async Task<List<DiskInfo>> ListDisksAsync(CancellationToken ct)
    {
        var list = new List<DiskInfo>();
        if (!OperatingSystem.IsWindows()) return list;
        var (_, output, _) = await PowerShellRunner.RunAsync(DisksScript, ct);
        return ParseDisks(output);
    }

    public static List<DiskInfo> ParseDisks(string json)
    {
        var list = new List<DiskInfo>();
        json = json.Trim();
        if (json.Length == 0) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
            foreach (var e in items)
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                string S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                bool B(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
                long L(string n) => e.TryGetProperty(n, out var v) && v.TryGetInt64(out var x) ? x : 0;
                var letters = new List<string>();
                if (e.TryGetProperty("Letters", out var ls))
                {
                    if (ls.ValueKind == JsonValueKind.Array) letters.AddRange(ls.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
                    else if (ls.ValueKind == JsonValueKind.String) letters.Add(ls.GetString()!);
                }
                list.Add(new DiskInfo((int)L("Number"), S("Name"), L("Size"), S("Bus"), B("IsSystem"), B("IsBoot"), S("Media"), letters, S("Serial")));
            }
        }
        catch (JsonException) { }
        return list.OrderBy(d => d.Number).ToList();
    }

    /// <summary>Why a disk must not be erased, or null</summary>
    public static string? DiskRefusal(DiskInfo d)
    {
        if (d.IsSystem || d.IsBoot) return "Windows starts from this disk.";
        foreach (var l in d.Letters)
            if (l.Length > 0 && VolumeRefusal(l[0]) is { } why) return $"{l}: {why}";
        return null;
    }

    /// <summary>Removes every partition, then overwrites the whole disk</summary>
    public static async Task<bool> WipeDiskAsync(DiskInfo d, WipeMethod m, WipeProgress? p, Action<string>? onLine, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        // the list may be old: a disk plugged in since then can have this number
        onLine?.Invoke($"Checking disk {d.Number}");
        var now = (await ListDisksAsync(ct)).FirstOrDefault(x => x.Number == d.Number);
        if (now is null || !now.IsSameAs(d))
            throw new InvalidOperationException($"Disk {d.Number} is not the disk you chose any more - drives were changed in the meantime. Nothing was erased, choose the disk again.");
        if (DiskRefusal(now) is { } why) throw new InvalidOperationException(why);
        onLine?.Invoke($"Removing the partitions of disk {d.Number}");
        // a disk that was never initialized has nothing to remove - that error is fine
        await PowerShellRunner.RunAsync($"Clear-Disk -Number {d.Number} -RemoveData -RemoveOEM -Confirm:$false -ErrorAction SilentlyContinue", ct);
        using var h = Native.OpenDevice($@"\\.\PhysicalDrive{d.Number}");
        long length = Native.DeviceLength(h);
        Log.Write($"WIPE disk {d.Number} ({d.Name}): {length} B, {m.Display}");
        onLine?.Invoke($"Overwriting disk {d.Number}");
        bool ok = await Task.Run(() => WipeDevice(h, length, m, p, ct), ct);
        CountDrive(length);
        return ok;
    }

    /// <summary>For the Activity page; one that failed or was cancelled does not count</summary>
    private static void CountDrive(long length)
    {
        ActivityStore.Count(ActivityCounter.DrivesErased);
        ActivityStore.Count(ActivityCounter.BytesErased, length);
    }

    /// <summary>Makes an erased disk usable again: GPT, one partition, quick format</summary>
    public static async Task<(bool Ok, string Error)> PrepareDiskAsync(int number, string fileSystem, string label, CancellationToken ct)
    {
        var script = $"""
            $ErrorActionPreference = 'Stop'
            Initialize-Disk -Number {number} -PartitionStyle GPT -ErrorAction SilentlyContinue
            New-Partition -DiskNumber {number} -UseMaximumSize -AssignDriveLetter | Format-Volume -FileSystem {fileSystem} -NewFileSystemLabel {PowerShellRunner.Quote(label)} -Confirm:$false | Out-Null
            'OK'
            """;
        var (code, output, err) = await PowerShellRunner.RunAsync(script, ct);
        return (code == 0 && output.Contains("OK"), err.Trim());
    }

    /// <summary>Quick-formats an erased partition again</summary>
    public static async Task<(bool Ok, string Error)> FormatVolumeAsync(char letter, string fileSystem, string label, CancellationToken ct)
    {
        var script = $"""
            $ErrorActionPreference = 'Stop'
            Format-Volume -DriveLetter {char.ToUpperInvariant(letter)} -FileSystem {fileSystem} -NewFileSystemLabel {PowerShellRunner.Quote(label)} -Force -Confirm:$false | Out-Null
            'OK'
            """;
        var (code, output, err) = await PowerShellRunner.RunAsync(script, ct);
        return (code == 0 && output.Contains("OK"), err.Trim());
    }

    /// <summary>SSD: tell the drive which blocks are free, so their old copies are erased by the drive itself</summary>
    public static async Task<bool> RetrimAsync(char letter, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var (code, _, _) = await PowerShellRunner.RunAsync($"Optimize-Volume -DriveLetter {char.ToUpperInvariant(letter)} -ReTrim -ErrorAction Stop", ct);
        return code == 0;
    }

    public static bool? IsSsd(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        return root is { Length: >= 2 } && root[1] == ':' ? Defrag.Defragmenter.IsSsd(root) : null;
    }
}
