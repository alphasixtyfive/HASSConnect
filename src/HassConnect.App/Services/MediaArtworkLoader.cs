using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace HassConnect.App.Services;

internal sealed class MediaArtworkLoader(SensorSession session)
{
    private const int CacheCapacity = 64;
    private readonly SemaphoreSlim _downloads = new(4, 4);
    private readonly Dictionary<(string Uri, int Pixels), BitmapImage> _images = [];

    public async Task<BitmapImage?> LoadAsync(string? artwork, int pixelWidth, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(artwork)) return null;
        var key = (artwork, pixelWidth);
        if (_images.TryGetValue(key, out var cached)) return cached;

        await _downloads.WaitAsync(ct);
        try
        {
            if (_images.TryGetValue(key, out cached)) return cached;
            var bytes = await session.LoadMediaArtworkAsync(artwork, ct);
            using var stream = new InMemoryRandomAccessStream();
            using var writer = new DataWriter(stream);
            writer.WriteBytes(bytes);
            await writer.StoreAsync().AsTask(ct);
            writer.DetachStream();
            stream.Seek(0);
            var image = new BitmapImage { DecodePixelWidth = pixelWidth };
            await image.SetSourceAsync(stream).AsTask(ct);
            ct.ThrowIfCancellationRequested();

            if (_images.Count >= CacheCapacity) _images.Remove(_images.Keys.First());
            _images[key] = image;
            return image;
        }
        finally { _downloads.Release(); }
    }
}
