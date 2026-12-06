using System.Diagnostics;
using System.Windows;
using Microsoft.Win32;

namespace Purgia.Wpf.Services;

public static class Dialogs
{
    private static Window? Owner => Application.Current?.MainWindow is { IsVisible: true } w ? w : null;

    public static bool Confirm(string message, string title = "Purgia")
    {
        var r = Owner is { } o
            ? MessageBox.Show(o, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        return r == MessageBoxResult.Yes;
    }

    public static void Info(string message, string title = "Purgia")
    {
        if (Owner is { } o) MessageBox.Show(o, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        else MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public static void Error(string message, string title = "Purgia – error")
    {
        if (Owner is { } o) MessageBox.Show(o, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        else MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    public static string? PickFolder(string? initial = null, string title = "Select a folder")
    {
        var dlg = new OpenFolderDialog { Title = title, Multiselect = false };
        if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)) dlg.InitialDirectory = initial;
        var owner = Owner;
        bool? ok = owner is null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
        return ok == true ? dlg.FolderName : null;
    }

    public static string? SaveFile(string defaultName, string filter = "CSV (semicolon-separated)|*.csv")
    {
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
        var dlg = new OpenFileDialog { Filter = filter, Title = title, CheckFileExists = true };
        var owner = Owner;
        bool? ok = owner is null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
        return ok == true ? dlg.FileName : null;
    }

    public static string[] OpenFiles(string title = "Select files", string filter = "All files|*.*")
    {
        var dlg = new OpenFileDialog { Filter = filter, Title = title, CheckFileExists = true, Multiselect = true };
        var owner = Owner;
        bool? ok = owner is null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
        return ok == true ? dlg.FileNames : Array.Empty<string>();
    }

    public static string[] PickFolders(string title = "Select folders")
    {
        var dlg = new OpenFolderDialog { Title = title, Multiselect = true };
        var owner = Owner;
        bool? ok = owner is null ? dlg.ShowDialog() : dlg.ShowDialog(owner);
        return ok == true ? dlg.FolderNames : Array.Empty<string>();
    }

    /// <summary>Opens Explorer and selects the file/folder</summary>
    public static void ShowInExplorer(string path)
    {
        try
        {
            if (File.Exists(path) || Directory.Exists(path))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (Path.GetDirectoryName(path) is { } dir && Directory.Exists(dir))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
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
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Error(ex.Message); }
    }
}
