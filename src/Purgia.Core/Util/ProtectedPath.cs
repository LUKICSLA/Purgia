using System.Security.AccessControl;
using System.Security.Principal;

namespace Purgia.Core.Util;

/// <summary>Folders only an administrator can change. A task that runs with high rights may start only a program from such a folder,
/// otherwise any program of the user could replace it and get the same rights</summary>
public static class ProtectedPath
{
    private const int GenericAll = 0x10000000, GenericWrite = 0x40000000;

    private const int Change = GenericAll | GenericWrite | (int)(FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes
        | FileSystemRights.WriteAttributes | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership);

    /// <summary>In the folders above: enough to rename or replace the folder. Creating something next to it is harmless (everybody may do that in C:\)</summary>
    private const int Replace = GenericAll | (int)(FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership);

    /// <summary>SYSTEM, Administrators, TrustedInstaller</summary>
    private static readonly HashSet<string> Trusted = new() { "S-1-5-18", "S-1-5-32-544", "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464" };

    /// <summary>The folder itself and the way to it; what is inside is not checked</summary>
    public static bool IsProtectedFolder(string folder) => IsProtectedFolder(folder, out _);

    /// <param name="weak">What others can change</param>
    public static bool IsProtectedFolder(string folder, out string? weak)
    {
        weak = folder;
        if (!OperatingSystem.IsWindows() || !Path.IsPathFullyQualified(folder) || folder.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        try
        {
            var dir = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
            if (!IsSafe(dir, Change)) return false;
            for (var up = dir.Parent; up is not null; up = up.Parent)
            {
                weak = up.FullName;
                // a drive itself cannot be deleted or renamed, on some PCs everybody has that right to C:\
                if (!IsSafe(up, up.Parent is null ? Replace & ~(int)FileSystemRights.Delete : Replace)) return false;
            }
            weak = null;
            return true;
        }
        catch (Exception ex) when (IsExpected(ex)) { return false; }
    }

    /// <summary>The program, everything it is installed with, and the way to it</summary>
    public static bool IsProtectedProgram(string exePath) => IsProtectedProgram(exePath, out _);

    /// <param name="weak">What others can change</param>
    public static bool IsProtectedProgram(string exePath, out string? weak)
    {
        weak = exePath;
        try
        {
            if (!File.Exists(exePath) || Path.GetDirectoryName(Path.GetFullPath(exePath)) is not { } folder || !IsProtectedFolder(folder, out weak)) return false;
            // the folder above holds Update.exe; for a program right in Program Files it is Program Files itself
            if (Path.GetDirectoryName(folder) is { } root && Path.GetPathRoot(root) != root && !IsProtectedFolder(root, out weak)) return false;
            var all = new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0, IgnoreInaccessible = false };
            var open = new Stack<DirectoryInfo>();
            open.Push(new DirectoryInfo(folder));
            while (open.TryPop(out var dir))
                foreach (var item in dir.EnumerateFileSystemInfos("*", all))
                {
                    weak = item.FullName;
                    if (!IsSafe(item, Change)) return false;
                    if (item is DirectoryInfo sub) open.Push(sub);
                }
            weak = null;
            return true;
        }
        catch (Exception ex) when (IsExpected(ex)) { return false; }
    }

    /// <summary>Creates a folder that everybody can read and only administrators can change; one that is there already must be like that</summary>
    public static void CreateFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            var security = AdministratorsOnly();
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(folder).Create(security);
        }
        if (!IsProtectedFolder(folder, out var weak))
            throw new IOException($"Programs that are not administrators can change “{weak}”, so a program would not be safe in “{folder}”. Nothing was changed.");
    }

    /// <summary>A new empty folder only administrators can open (needs administrator rights)</summary>
    public static string CreateTemp()
    {
        var security = AdministratorsOnly();
        var dir = new DirectoryInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", "purgia_" + Guid.NewGuid().ToString("N")));
        dir.Create(security);
        // somebody else's folder of that name would keep its own rights
        if (!IsSafe(dir, Change)) throw new IOException("The temporary folder is not protected.");
        return dir.FullName;
    }

    private static DirectorySecurity AdministratorsOnly()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        return security;
    }

    private static bool IsSafe(FileSystemInfo item, int forbidden)
    {
        if ((item.Attributes & FileAttributes.ReparsePoint) != 0) return false; // leads somewhere else
        FileSystemSecurity security = item is DirectoryInfo d
            ? d.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner)
            : ((FileInfo)item).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        return IsSafe(security, forbidden);
    }

    internal static bool IsSafe(FileSystemSecurity security, bool aboveProgram) => IsSafe(security, aboveProgram ? Replace : Change);

    private static bool IsSafe(FileSystemSecurity security, int forbidden)
    {
        // the owner may always change the rights
        if (security.GetOwner(typeof(SecurityIdentifier)) is not { } owner || !Trusted.Contains(owner.Value)) return false;
        var raw = new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0);
        if (raw.DiscretionaryAcl is not { } acl) return false; // no list = everybody may do everything
        foreach (var ace in acl)
        {
            if ((ace.AceFlags & AceFlags.InheritOnly) != 0) continue;
            if (ace is not QualifiedAce { AceQualifier: AceQualifier.AccessAllowed } allow) continue;
            if ((allow.AccessMask & forbidden) != 0 && !Trusted.Contains(allow.SecurityIdentifier.Value)) return false;
        }
        return true;
    }

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException or ArgumentException or NotSupportedException;
}
