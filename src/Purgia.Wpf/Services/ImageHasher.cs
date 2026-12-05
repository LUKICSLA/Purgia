using System.Windows.Media;
using System.Windows.Media.Imaging;
using Purgia.Core.Analysis;

namespace Purgia.Wpf.Services;

/// <summary>dHash via WIC (9*8 grey decode)</summary>
public static class ImageHasher
{
    public static ulong? Hash(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bi.DecodePixelWidth = 9;
            bi.DecodePixelHeight = 8;
            bi.StreamSource = fs;
            bi.EndInit();
            bi.Freeze();
            var gray = new FormatConvertedBitmap(bi, PixelFormats.Gray8, null, 0);
            gray.Freeze();
            if (gray.PixelWidth != 9 || gray.PixelHeight != 8) return null;
            var px = new byte[72];
            gray.CopyPixels(px, 9, 0);
            return SimilarImageFinder.DHash(px);
        }
        catch
        {
            return null; // not decodable
        }
    }

    /// <summary>A small thumbnail for lists (null for non-images)</summary>
    public static ImageSource? Thumbnail(string path, int width = 64)
    {
        if (!SimilarImageFinder.ImageExtensions.Contains(Path.GetExtension(path))) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = width;
            bi.StreamSource = fs;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }
}
