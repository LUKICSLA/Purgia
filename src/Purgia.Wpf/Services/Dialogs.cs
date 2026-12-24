using System.Windows;
using Microsoft.Win32;
using Purgia.Core.Util;

namespace Purgia.Wpf.Services;

public static class Dialogs
{
    /// <summary>Self-test: takes every message instead of showing it (kind, text); questions are answered No, nothing is picked</summary>
    internal static Action<string, string>? Intercept { get; set; }

    private static bool Taken(string kind, string text)
    {
        if (Intercept is not { } take) return false;
        take(kind, text);
        return true;
    }

    private static Window? Owner => Application.Current?.MainWindow is { IsVisible: true } w ? w : null;

    public static bool Confirm(string message, string title = "Purgia")
    {
        if (Taken("question", message)) return false;
        var r = Owner is { } o
            ? MessageBox.Show(o, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        return r == MessageBoxResult.Yes;
    }

    public static void Info(string message, string title = "Purgia")
    {
        if (Taken("message", message)) return;
        if (Owner is { } o) MessageBox.Show(o, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        else MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public static void Error(string message, string title = "Purgia – error")
    {
        if (Taken("error", message)) return;
        if (Owner is { } o) MessageBox.Show(o, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        else MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public static string? PickFolder(string? initial = null, string title = "Select a folder")
    {
        if (Taken("picker", title)) return null;
        var dlg = new OpenFolderDialog { Title = title, Multiselect = false };
        if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)) dlg.InitialDirectory = initial;
        var owner = Owner;
        bool? ok = owner is null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
        return ok == true ? dlg.FolderName : null;
    }

    public static string? SaveFile(string defaultName, string filter = "CSV (semicolon-separated)|*.csv")
    {
        if (Taken("picker", defaultName)) return null;
        var dlg = new SaveFileDialog
        {
            FileName = defaultName,
            Filter = filter,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            OverwritePrompt = true,
        };
        var owner = Owner;
        bool? ok = owner is null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
        return ok == true ? dlg.FileName : null;
    }

    public static string? OpenFile(string filter, string title = "Open")
    {
        if (Taken("picker", title)) return null;
        var dlg = new OpenFileDialog { Filter = filter, Title = title, CheckFileExists = true };
        var owner = Owner;
        bool? ok = owner is null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
        return ok == true ? dlg.FileName : null;
    }

    public static string[] OpenFiles(string title = "Select files", string filter = "All files|*.*")
    {
        if (Taken("picker", title)) return Array.Empty<string>();
        var dlg = new OpenFileDialog { Filter = filter, Title = title, CheckFileExists = true, Multiselect = true };
        var owner = Owner;
        bool? ok = owner is null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
        return ok == true ? dlg.FileNames : Array.Empty<string>();
    }

    public static string[] PickFolders(string title = "Select folders")
    {
        if (Taken("picker", title)) return Array.Empty<string>();
        var dlg = new OpenFolderDialog { Title = title, Multiselect = true };
        var owner = Owner;
        bool? ok = owner is null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
        return ok == true ? dlg.FolderNames : Array.Empty<string>();
    }

    /// <summary>The first items on lines of their own, then how many more there are</summary>
    public static string List(IReadOnlyCollection<string> items, int max = 10) =>
        string.Join("\n", items.Take(max)) + (items.Count > max ? $"\n… and {items.Count - max:N0} more" : "");

    /// <summary>Opens a program, document or address and says when Windows cannot</summary>
    public static void Open(string target, string args = "")
    {
        try { ProcessRunner.Open(target, args); }
        catch (Exception ex) { Error(ex.Message); }
    }

    /// <summary>Opens Explorer and selects the file/folder</summary>
    public static void ShowInExplorer(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                ProcessRunner.Open("explorer.exe", $"/select,\"{path}\"");
            else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir))
                ProcessRunner.Open("explorer.exe", $"\"{dir}\"");
        }
        catch (Exception ex)
        {
            Error(ex.Message);
        }
    }

    public static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            ProcessRunner.Open("explorer.exe", $"\"{path}\"");
        }
        catch (Exception ex) { Error(ex.Message); }
    }
}
