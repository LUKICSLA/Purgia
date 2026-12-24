using System.Windows.Media;
using System.Windows.Media.Imaging;
using Purgia.Core.Recovery;
using Purgia.Core.Util;

namespace Purgia.Wpf.ViewModels;

public partial class RecoveryViewModel
{
    public RecoveryRowVm? SelectedRow
    {
        get => _selectedRow;
        set { if (SetProperty(ref _selectedRow, value)) _ = LoadPreviewAsync(value); }
    }

    public ImageSource? PreviewImage { get => _previewImage; private set => SetProperty(ref _previewImage, value); }
    public string? PreviewText { get => _previewText; private set => SetProperty(ref _previewText, value); }
    public string? PreviewMessage { get => _previewMessage; private set => SetProperty(ref _previewMessage, value); }
    public string PreviewInfo { get => _previewInfo; private set => SetProperty(ref _previewInfo, value); }

    private async Task LoadPreviewAsync(RecoveryRowVm? row)
    {
        _previewCts?.Cancel();
        var cts = _previewCts = new CancellationTokenSource();
        PreviewImage = null;
        PreviewText = null;
        PreviewMessage = null;
        PreviewInfo = "";
        if (row is null) { PreviewMessage = "Select a file to see its preview."; return; }

        var f = row.File;
        PreviewInfo = string.Join("\n", new[]
        {
            f.IsCarved ? $"Type: {f.Kind} (found by deep scan)" : $"Path: {f.FullPath}",
            $"Size: {ByteSize.Format(f.Size)} ({f.Size:N0} B)",
            f.ModifiedUtc > DateTime.MinValue.AddDays(1) ? $"Modified: {f.ModifiedUtc.ToLocalTime():d MMM yyyy HH:mm}" : null,
            $"Chance: {row.ChanceText}",
            f.IsResident ? "Stored directly in the MFT record" : f.Fragments > 0 ? $"Fragments: {f.Fragments:N0} · first cluster {f.FirstCluster:N0}" : null,
            f.Note is null ? null : "Layout: " + f.Note,
        }.Where(x => x is not null));

        var vol = _volume;
        if (vol is null) return;
        if (f.Chance is RecoveryChance.Overwritten or RecoveryChance.Unsupported)
        {
            PreviewMessage = f.Chance == RecoveryChance.Overwritten
                ? "No preview – another file has already overwritten the content."
                : "No preview – the file is compressed or encrypted by NTFS.";
            return;
        }

        var ext = row.Extension;
        bool image = PreviewImageExts.Contains(ext) && f.Size <= 48L << 20;
        int max = image ? (int)f.Size : 64 * 1024;
        PreviewMessage = "Loading preview…";
        try
        {
            var result = await Task.Run(() =>
            {
                var data = vol.ReadContent(f, max);
                if (cts.IsCancellationRequested) return default;
                if (image)
                {
                    try
                    {
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.DecodePixelWidth = 640;
                        bi.StreamSource = new MemoryStream(data);
                        bi.EndInit();
                        bi.Freeze();
                        return (Image: (ImageSource?)bi, Text: (string?)null, Message: (string?)null);
                    }
                    catch
                    {
                        return (null, TextPreview.HexDump(data, 512), "The image cannot be decoded – its data may be damaged or the format needs a codec. First bytes:");
                    }
                }
                if (TextPreview.IsText(ext, data))
                    return (null, TextPreview.Decode(data), null);
                return (null, TextPreview.HexDump(data, 1024), "Binary file – first bytes:");
            }, cts.Token);
            if (cts.IsCancellationRequested) return;
            PreviewImage = result.Image;
            PreviewText = result.Text;
            PreviewMessage = result.Message;

            // structure check of the whole file (quick for most files)
            if (f.Integrity == IntegrityState.NotChecked && CarveFormats.CanVerify(ext) && f.Size <= 256L << 20)
            {
                await Task.Run(() => vol.CheckIntegrity(f), cts.Token);
                row.Refresh();
            }
            if (!cts.IsCancellationRequested && f.Integrity is IntegrityState.Valid or IntegrityState.Damaged)
                PreviewInfo += f.Integrity == IntegrityState.Valid
                    ? "\nStructure: ✓ complete and consistent"
                    : "\nStructure: ✗ damaged – the file will probably not open correctly";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!cts.IsCancellationRequested) PreviewMessage = "Preview failed: " + ex.Message;
        }
    }
}
