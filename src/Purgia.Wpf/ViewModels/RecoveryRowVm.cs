using Purgia.Core.Recovery;
using Purgia.Wpf.Mvvm;

namespace Purgia.Wpf.ViewModels;

public sealed class RecoveryRowVm : ObservableObject
{
    private bool _isChecked;
    private readonly Action _onChanged;

    public RecoveryRowVm(DeletedFile f, Action onChanged)
    {
        File = f;
        _onChanged = onChanged;
    }

    public DeletedFile File { get; }
    public string Name => File.Name;
    public string Folder => File.Folder;
    public bool IsCarved => File.IsCarved;
    public long Size => File.Size;
    public DateTime ModifiedUtc => File.ModifiedUtc;
    public string Extension => System.IO.Path.GetExtension(File.Name).TrimStart('.').ToLowerInvariant();

    public string ChanceKey => File.Chance switch
    {
        RecoveryChance.Excellent => "ok",
        RecoveryChance.Partial => "warn",
        RecoveryChance.Overwritten => "bad",
        _ => "unknown",
    };

    public string ChanceText => File.Chance switch
    {
        RecoveryChance.Excellent => "Excellent",
        RecoveryChance.Partial => $"Partial ({File.OverwrittenShare:P0} overwritten)",
        RecoveryChance.Overwritten => "Overwritten",
        _ => "Unsupported",
    };

    public bool CanRecover => File.CanRecover;

    public bool IsChecked
    {
        get => _isChecked;
        set { if (SetProperty(ref _isChecked, value && CanRecover)) _onChanged(); }
    }

    public void SetCheckedSilently(bool v) { _isChecked = v && CanRecover; OnPropertyChanged(nameof(IsChecked)); }

    public int Fragments => File.Fragments;
    public string? Note => File.Note;

    public string IntegrityKey => File.Integrity switch
    {
        IntegrityState.Valid => "ok", IntegrityState.Damaged => "bad", IntegrityState.Unknown => "unknown", _ => "",
    };

    public string IntegrityText => File.Integrity switch
    {
        IntegrityState.Valid => "✓ Valid", IntegrityState.Damaged => "✗ Damaged", IntegrityState.Unknown => "– cannot verify", _ => "",
    };

    /// <summary>Refresh after chance/integrity changed</summary>
    public void Refresh()
    {
        foreach (var p in new[] { nameof(ChanceKey), nameof(ChanceText), nameof(CanRecover), nameof(IntegrityKey), nameof(IntegrityText) })
            OnPropertyChanged(p);
        if (!CanRecover && _isChecked) { _isChecked = false; OnPropertyChanged(nameof(IsChecked)); }
    }
}
