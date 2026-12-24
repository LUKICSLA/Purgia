namespace Purgia.Core.Util;

/// <summary>Windows tools by their full path. A bare "reg.exe" is also looked for in Purgia's own folder and in the current folder
/// (the one Explorer opened Purgia on), where a downloaded file could pose as it</summary>
public static class SystemExe
{
    /// <summary>"reg.exe" -> "C:\Windows\System32\reg.exe"; a tool that is not part of Windows and a full path stay as they are</summary>
    public static string Find(string name)
    {
        if (!OperatingSystem.IsWindows() || name.AsSpan().IndexOfAny('\\', '/', ':') >= 0) return name;
        var system = Environment.SystemDirectory;
        foreach (var dir in new[] { system, Path.Combine(system, "WindowsPowerShell", "v1.0"), Environment.GetFolderPath(Environment.SpecialFolder.Windows) })
            if (dir.Length > 0 && File.Exists(Path.Combine(dir, name))) return Path.Combine(dir, name);
        return name;
    }

    /// <summary>winget is not a part of Windows folders: the App Installer puts it into a folder of the user's apps</summary>
    public static string Winget() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
}
