using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Purgia.Core.Util;

namespace Purgia.Core.SystemTools;

/// <summary>Starts a program with the normal rights of the person at the screen, even from a process running as administrator</summary>
public static class DesktopUser
{
    /// <summary>For a command any program of the user can write, such as an uninstall command in HKCU: runs it with normal rights.
    /// When it needs more, Windows asks (UAC) the same way as when it is started from the desktop</summary>
    /// <returns>To wait for its end, null = not known</returns>
    public static Process? StartCommand(string file, string arguments)
    {
        var exe = SystemExe.Find(file);
        try
        {
            if (Path.IsPathFullyQualified(exe)) return StartAsShell(exe, arguments);
        }
        catch (Win32Exception ex) { Log.Write($"START {exe} through the command line: {ex.Message}"); } // needs administrator rights, or is not a program (.bat, .lnk)
        return StartAsShell(SystemExe.Find("cmd.exe"), $"/d /s /c \"start \"\" /wait \"{exe}\" {arguments}\"", noWindow: true);
    }

    public static void Start(string exe, string arguments = "")
    {
        if (!Admin.IsElevated)
        {
            Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })?.Dispose();
            return;
        }
        try { StartAsShell(exe, arguments)?.Dispose(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Log.Write("ERROR start with normal rights: " + ex.Message);
            if (arguments.Length > 0) throw;
            // Explorer already runs with normal rights and opens the program itself
            Process.Start(new ProcessStartInfo(SystemExe.Find("explorer.exe"), $"\"{exe}\"") { UseShellExecute = false })?.Dispose();
        }
    }

    /// <summary>Borrows the token of Explorer, which always runs as the signed-in user</summary>
    private static Process? StartAsShell(string exe, string arguments, bool noWindow = false)
    {
        if (GetWindowThreadProcessId(GetShellWindow(), out uint pid) == 0 || pid == 0) throw new InvalidOperationException("The desktop is not running.");
        IntPtr process = IntPtr.Zero, token = IntPtr.Zero, copy = IntPtr.Zero;
        try
        {
            process = Check(OpenProcess(0x1000 /* query limited */, false, pid));
            if (!OpenProcessToken(process, 0x0002 | 0x0008 /* duplicate, query */, out token)) throw new Win32Exception();
            const uint access = 0x0001 | 0x0002 | 0x0008 | 0x0080 | 0x0100; // assign primary, duplicate, query, adjust default, adjust session
            if (!DuplicateTokenEx(token, access, IntPtr.Zero, 2, 1, out copy)) throw new Win32Exception();
            var si = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>() };
            var command = new StringBuilder($"\"{exe}\"{(arguments.Length > 0 ? " " + arguments : "")}");
            if (!CreateProcessWithTokenW(copy, 0, exe, command, noWindow ? 0x08000000u : 0, IntPtr.Zero, Path.GetDirectoryName(exe), ref si, out var pi)) throw new Win32Exception();
            try { return Process.GetProcessById(pi.dwProcessId); } // the open handle keeps the number from being used again
            catch (ArgumentException) { return null; } // has ended already
            finally
            {
                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
            }
        }
        finally
        {
            foreach (var h in new[] { copy, token, process }) if (h != IntPtr.Zero) CloseHandle(h);
        }
    }

    private static IntPtr Check(IntPtr handle) => handle != IntPtr.Zero ? handle : throw new Win32Exception();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll", SetLastError = true)] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attributes, int level, int type, out IntPtr copy);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessWithTokenW(IntPtr token, uint logon, string application, StringBuilder command, uint flags, IntPtr environment,
        string? folder, ref StartupInfo si, out ProcessInformation pi);
}
