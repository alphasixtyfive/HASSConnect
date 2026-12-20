using HassConnect.HomeAssistant;

namespace HassConnect.App.Services;

internal sealed partial class SensorSession
{
    // The window uses the identity to discard a library opened for an earlier pairing.
    public object? MediaConnectionIdentity => Volatile.Read(ref _quickActionConnection);

    public Task<MediaPlayerState?> GetMediaPlayerStateAsync(string entityId, CancellationToken ct) =>
        ReadMediaPlayerAsync((client, token) => client.GetMediaPlayerStateAsync(entityId, token), ct);

    public Task<MediaPlayerState?> GetPlaybackStateAsync(string entityId, MediaPlayerState? previous, CancellationToken ct) =>
        ReadMediaPlayerAsync((client, token) => client.GetPlaybackStateAsync(entityId, previous, token), ct);

    public Task<MediaBrowseFolder> BrowseMediaAsync(string entityId, MediaBrowseItem? folder, CancellationToken ct) =>
        ReadMediaPlayerAsync((client, token) => client.BrowseMediaAsync(entityId, folder, token), ct);

    public Task<IReadOnlyList<MediaBrowseItem>> SearchMediaAsync(string entityId, MediaBrowseItem? folder, string query,
        CancellationToken ct) =>
        ReadMediaPlayerAsync((client, token) => client.SearchMediaAsync(entityId, folder, query, token), ct);

    public Task InvokeMediaPlayerAsync(string entityId, MediaPlayerCommand command, CancellationToken ct) =>
        WriteMediaPlayerAsync((client, token) => client.InvokeMediaPlayerAsync(entityId, command, token), ct);

    public Task PlayMediaAsync(string entityId, MediaBrowseItem item, CancellationToken ct) =>
        WriteMediaPlayerAsync((client, token) => client.PlayMediaAsync(entityId, item, token), ct);

    public Task<byte[]> LoadMediaArtworkAsync(string artwork, CancellationToken ct) =>
        ReadMediaPlayerAsync((client, token) => client.DownloadMediaArtworkAsync(artwork, token), ct);

    private async Task<T> ReadMediaPlayerAsync<T>(Func<HaClient, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, ct);
        var connection = QuickActionConnectionOrThrow();
        using var client = new HaClient(connection.Server, connection.AccessToken);
        var result = await read(client, linked.Token);
        EnsureMediaConnection(connection);
        return result;
    }

    private async Task WriteMediaPlayerAsync(Func<HaClient, CancellationToken, Task> write, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, ct);
        var connection = QuickActionConnectionOrThrow();
        await _quickActionGate.WaitAsync(linked.Token);
        try
        {
            EnsureMediaConnection(connection);
            using var client = new HaClient(connection.Server, connection.AccessToken);
            await write(client, linked.Token);
        }
        finally { _quickActionGate.Release(); }
    }

    private void EnsureMediaConnection(QuickActionConnection connection)
    {
        if (!ReferenceEquals(connection, Volatile.Read(ref _quickActionConnection)))
            throw new InvalidOperationException("The Home Assistant connection changed.");
    }
}
