using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MaiDeck.Services;

namespace MaiDeck.Helpers;

/// <summary>Decodes jacket bytes into frozen WPF ImageSources (cached).</summary>
public static class ImageCache
{
    private static readonly ConcurrentDictionary<int, ImageSource> Songs = new();
    private static readonly ConcurrentDictionary<string, ImageSource> ByHash = new();
    private static ImageSource? _default;

    public static ImageSource Default => _default ??= Decode(Embedded.DefaultCover) ?? CreateFallback();

    public static void Clear()
    {
        Songs.Clear();
        ByHash.Clear();
    }

    public static ImageSource? Decode(byte[]? data)
    {
        if (data is null || data.Length < 20) return null;
        try
        {
            using var ms = new MemoryStream(data);
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bi.DecodePixelWidth = 180;
            bi.StreamSource = ms;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch
        {
            return null;
        }
    }

    public static ImageSource ForSong(int musicId, JacketService? jackets, bool allowRemote = false)
    {
        if (Songs.TryGetValue(musicId, out var cached)) return cached;
        ImageSource? img = null;
        if (jackets is not null)
        {
            try
            {
                var (bytes, _) = jackets.GetAsync(musicId, allowRemote).GetAwaiter().GetResult();
                img = Decode(bytes);
            }
            catch
            {
                img = null;
            }
        }
        img ??= Default;
        Songs[musicId] = img;
        return img;
    }

    private static ImageSource CreateFallback()
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xEA, 0xF8, 0xFF)), null, new System.Windows.Rect(0, 0, 160, 160));
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x66, 0xCC, 0xFF)), null, new System.Windows.Point(80, 80), 34, 34);
            dc.DrawEllipse(new SolidColorBrush(Colors.White), null, new System.Windows.Point(80, 80), 12, 12);
        }
        var rtb = new RenderTargetBitmap(160, 160, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }
}
