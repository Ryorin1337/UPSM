using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using UPSM.Core.Data;
using Windows.Storage.Streams;
using Windows.UI;

namespace UPSM.App.Services;

/// <summary>
/// Loads extracted cover art and avatar BLOBs directly from SQLite catalog_media
/// with bounded in-memory LRU caching for smooth virtualized scrolling.
/// </summary>
public sealed class MediaCacheService
{
    private readonly WorkspaceService _workspace;
    private readonly object _lock = new();
    private readonly Dictionary<(string Key, string Kind), BitmapImage> _cache = new();
    private readonly LinkedList<(string Key, string Kind)> _lru = new();
    private const int MaxEntries = 220;

    public MediaCacheService(WorkspaceService workspace)
    {
        _workspace = workspace;
    }

    public BitmapImage? TryGetCached(string mediaKey, string kind)
    {
        if (string.IsNullOrEmpty(mediaKey)) return null;
        var cacheKey = (mediaKey, kind);
        lock (_lock)
        {
            return _cache.TryGetValue(cacheKey, out var cached) ? cached : null;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _cache.Clear();
            _lru.Clear();
        }
    }

    public async Task<BitmapImage?> GetImageAsync(string mediaKey, string kind)
    {
        if (string.IsNullOrEmpty(mediaKey)) return null;
        var cacheKey = (mediaKey, kind);

        lock (_lock)
        {
            if (_cache.TryGetValue(cacheKey, out var cached))
            {
                _lru.Remove(cacheKey);
                _lru.AddFirst(cacheKey);
                return cached;
            }
        }

        MediaBlob? blob = await Task.Run(() => _workspace.GetMediaBlob(mediaKey, kind));
        if (blob is null || blob.Data.Length == 0)
            return null;

        var bitmap = new BitmapImage();
        using (var stream = new InMemoryRandomAccessStream())
        {
            await stream.WriteAsync(blob.Data.AsBuffer());
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
        }

        lock (_lock)
        {
            if (!_cache.ContainsKey(cacheKey))
            {
                _cache[cacheKey] = bitmap;
                _lru.AddFirst(cacheKey);
                while (_lru.Count > MaxEntries)
                {
                    var last = _lru.Last!.Value;
                    _lru.RemoveLast();
                    _cache.Remove(last);
                }
            }
        }

        return bitmap;
    }

    public async Task<BitmapImage?> GetBlurredBackgroundAsync(string bgKey, float sigma = 9f)
    {
        if (string.IsNullOrEmpty(bgKey)) return null;
        var cacheKey = (bgKey, "bg_blur");

        lock (_lock)
        {
            if (_cache.TryGetValue(cacheKey, out var cached))
            {
                _lru.Remove(cacheKey);
                _lru.AddFirst(cacheKey);
                return cached;
            }
        }

        byte[]? blurred = await Task.Run(() =>
        {
            var blob = _workspace.GetMediaBlob(bgKey, "cover_full")
                    ?? _workspace.GetMediaBlob(bgKey, "cover_thumb");
            return blob is not null && blob.Data.Length > 0
                ? ImageBlurHelper.CreateBlurredJpeg(blob.Data, sigma, 420, 220)
                : null;
        });

        if (blurred is null || blurred.Length == 0)
            return null;

        var bitmap = new BitmapImage();
        using (var stream = new InMemoryRandomAccessStream())
        {
            await stream.WriteAsync(blurred.AsBuffer());
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
        }

        lock (_lock)
        {
            if (!_cache.ContainsKey(cacheKey))
            {
                _cache[cacheKey] = bitmap;
                _lru.AddFirst(cacheKey);
                while (_lru.Count > MaxEntries)
                {
                    var last = _lru.Last!.Value;
                    _lru.RemoveLast();
                    _cache.Remove(last);
                }
            }
        }

        return bitmap;
    }

    public static SolidColorBrush GetPlaceholderBrush(string seedText)
    {
        int h = 7;
        foreach (char c in seedText ?? string.Empty)
            h = (h * 31 + c) % 360;
        var color = HslToColor(h, 0.55, 0.42);
        return new SolidColorBrush(color);
    }

    private static Color HslToColor(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = l - c / 2.0;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }

        return Color.FromArgb(
            255,
            (byte)Math.Clamp((r + m) * 255, 0, 255),
            (byte)Math.Clamp((g + m) * 255, 0, 255),
            (byte)Math.Clamp((b + m) * 255, 0, 255));
    }
}
