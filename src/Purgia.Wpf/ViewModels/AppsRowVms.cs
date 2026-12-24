using Purgia.Core.SystemTools;
using Purgia.Core.Util;
using Purgia.Wpf.Mvvm;

namespace Purgia.Wpf.ViewModels;

public sealed class AppRowVm(InstalledApp app, InstallTrace? trace, Action onChanged) : ObservableObject
{
    private bool _isChecked;

    public InstalledApp App { get; } = app;
    public InstallTrace? Trace { get; } = trace;
    public string Name => App.Name;
    public string Publisher => App.Publisher;
    public string Version => App.Version;
    public DateTime? InstallDate => App.InstallDate;
    public string InstallDateText => App.InstallDate?.ToString("d MMM yyyy") ?? "";
    public long Size => App.SizeBytes;
    public string SizeText => App.SizeBytes > 0 ? ByteSize.Format(App.SizeBytes) : "";
    public string Scope => App.PerUser ? "user" : App.Is32Bit ? "all users (32-bit)" : "all users";
    public bool IsChecked { get => _isChecked; set { if (SetProperty(ref _isChecked, value)) onChanged(); } }
    public string Note => App.UninstallerMissing ? "Uninstaller missing - use Force removal" : Trace is not null ? "Tracked install" : "";
    public bool NoteIsWarning => App.UninstallerMissing;
}

public sealed class LeftoverRowVm(Leftover item, Action onChanged) : ObservableObject
{
    private bool _isChecked = item.Confidence == LeftoverConfidence.High;

    public Leftover Item { get; } = item;
    public bool IsChecked { get => _isChecked; set { if (SetProperty(ref _isChecked, value)) onChanged(); } }
    public string Kind => Item.Kind switch
    {
        LeftoverKind.Folder => "Folder",
        LeftoverKind.File => "File",
        LeftoverKind.RegistryKey => "Registry key",
        LeftoverKind.RegistryValue => "Registry value",
        LeftoverKind.Service => "Service",
        _ => "Scheduled task",
    };
    public string Location => Item.ValueName is null ? Item.Path : $"{Item.Path}  ->  {Item.ValueName}";
    public string Reason => Item.Reason;
    public string Confidence => Item.Confidence == LeftoverConfidence.High ? "Sure" : "Likely";
    public bool IsSure => Item.Confidence == LeftoverConfidence.High;
    public long Size => Item.Size;
    public string SizeText => Item.Size > 0 ? ByteSize.Format(Item.Size) : "";
}

public sealed class BrowserExtensionRowVm(BrowserExtension ext)
{
    public BrowserExtension Ext { get; } = ext;
    public string Browser => Ext.Profile.Length > 0 ? $"{Ext.Browser} - {Ext.Profile}" : Ext.Browser;
    public string Name => Ext.Name;
    public string Version => Ext.Version;
    public string State => Ext.Enabled ? "On" : "Off";
    public string Flags => string.Join(", ", new[]
    {
        Ext.AllSites ? "reads all websites" : "", Ext.OutsideStore ? (Ext.IsFirefox ? "not signed" : "not from the store") : "", Ext.Managed ? "installed by a policy" : "",
    }.Where(f => f.Length > 0));
    public bool Suspicious => Ext.AllSites && Ext.OutsideStore;
    public long Size => Ext.Size;
    public string SizeText => Ext.Size > 0 ? ByteSize.Format(Ext.Size) : "";
    public string Description => Ext.Description;
}

public sealed class TraceRowVm(InstallTrace trace, InstalledApp? app)
{
    public InstallTrace Trace { get; } = trace;
    public InstalledApp? App { get; } = app;
    public string Name => Trace.Name;
    public string DateText => Trace.CreatedUtc.ToLocalTime().ToString("d MMM yyyy HH:mm");
    public string Contents
    {
        get
        {
            var parts = new List<string>();
            void Add(LeftoverKind k, string one, string many) { int n = Trace.Count(k); if (n > 0) parts.Add($"{n} {(n == 1 ? one : many)}"); }
            Add(LeftoverKind.Folder, "folder", "folders");
            Add(LeftoverKind.File, "file", "files");
            Add(LeftoverKind.RegistryKey, "registry key", "registry keys");
            Add(LeftoverKind.RegistryValue, "startup value", "startup values");
            Add(LeftoverKind.Service, "service", "services");
            Add(LeftoverKind.Task, "task", "tasks");
            return parts.Count == 0 ? "nothing recorded" : string.Join(", ", parts);
        }
    }
    public string State => App is not null ? "Installed" : "Not installed any more";
}
