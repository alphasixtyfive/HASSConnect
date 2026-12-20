using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace HassConnect.App.Services;

internal sealed class MediaArtworkLoader(SensorSession session)
{
    private const int CacheCapacity = 64;
    private readonly SemaphoreSlim _downloads = new(4, 4);
    private readonly Dictionary<(string Uri, int Pixels), BitmapImage> _images = [];
    private readonly Dictionary<(string Uri, int Pixels), ImageLoad> _loading = [];

    private sealed class ImageLoad(CancellationTokenSource stop, Task<BitmapImage> image)
    {
        public CancellationTokenSource Stop { get; } = stop;
        public Task<BitmapImage> Image { get; } = image;
        public int Readers;
    }

    public async Task<BitmapImage?> LoadAsync(string? artwork, int pixelWidth, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(artwork)) return null;
        ct.ThrowIfCancellationRequested();
        var key = (artwork, pixelWidth);
        if (_images.TryGetValue(key, out var cached)) return cached;

        // Rows share the decoded image, but each row can be recycled independently.
        if (!_loading.TryGetValue(key, out var load))
        {
            var stop = new CancellationTokenSource();
            load = new(stop, DownloadAsync(key, stop.Token));
            _loading.Add(key, load);
        }
        load.Readers++;
        try { return await load.Image.WaitAsync(ct); }
        finally
        {
            if (--load.Readers == 0)
            {
                _loading.Remove(key);
                if (!load.Image.IsCompleted) load.Stop.Cancel();
                load.Stop.Dispose();
            }
        }
    }

    private async Task<BitmapImage> DownloadAsync((string Uri, int Pixels) key, CancellationToken ct)
    {
        await _downloads.WaitAsync(ct);
        try
        {
            var bytes = await session.LoadMediaArtworkAsync(key.Uri, ct);
            using var stream = new InMemoryRandomAccessStream();
            using var writer = new DataWriter(stream);
            writer.WriteBytes(bytes);
            await writer.StoreAsync().AsTask(ct);
            writer.DetachStream();
            stream.Seek(0);
            var image = new BitmapImage { DecodePixelWidth = key.Pixels };
            await image.SetSourceAsync(stream).AsTask(ct);
            ct.ThrowIfCancellationRequested();

            if (_images.Count >= CacheCapacity) _images.Remove(_images.Keys.First());
            _images[key] = image;
            return image;
        }
        finally { _downloads.Release(); }
    }
}
