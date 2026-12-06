using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Purgia.Core.Util;

namespace Purgia.Wpf.Services;

/// <summary>"Erase securely" on several items starts Purgia once per item - the first window takes them all</summary>
public static class EraseQueue
{
    private const string PipeName = "Purgia.EraseQueue";
    private const string MutexName = @"Local\Purgia.EraseQueue";
    private static Mutex? _mutex;

    /// <summary>True when another Purgia window took the path (this process can exit)</summary>
    public static bool TryForward(string path)
    {
        try
        {
            _mutex = new Mutex(true, MutexName, out bool created);
            if (created) return false; // this process is the first one
            _mutex.Dispose();
            _mutex = null;
        }
        catch (UnauthorizedAccessException)
        {
            // the mutex belongs to Purgia running as administrator - it exists, so forward to it
            _mutex = null;
        }
        catch (WaitHandleCannotBeOpenedException) { return false; }

        for (int i = 0; i < 40; i++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                client.Connect(250);
                using var w = new StreamWriter(client);
                w.WriteLine(path);
                w.Flush();
                return true;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException ex)
            {
                // an older Purgia window as administrator that does not accept this window - open our own
                Log.Write("ERASE QUEUE forward refused: " + ex.Message);
                return false;
            }
        }
        return false;
    }

    /// <summary>The main window receives paths sent by other Purgia processes (also not elevated ones)</summary>
    public static void StartServer(Action<string> onPath)
    {
        try { _mutex ??= new Mutex(true, MutexName, out _); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException) { }
        new Thread(() =>
        {
            int failures = 0;
            while (failures < 20)
            {
                try
                {
                    using var server = CreateServer();
                    server.WaitForConnection();
                    failures = 0;
                    using var r = new StreamReader(server);
                    while (r.ReadLine() is { } line)
                        if (line.Length > 0) onPath(line);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // another Purgia window already listens
                    failures++;
                    Thread.Sleep(1000);
                }
            }
        }) { IsBackground = true, Name = "Purgia.EraseQueue" }.Start();
    }

    /// <summary>The pipe lets the same user write to it also from a process that is not elevated</summary>
    private static NamedPipeServerStream CreateServer()
    {
        if (!OperatingSystem.IsWindows()) return new NamedPipeServerStream(PipeName, PipeDirection.In, 1);
        var security = new PipeSecurity();
        var user = WindowsIdentity.GetCurrent().User;
        if (user is not null) security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, security);
    }
}
