using System.Net.WebSockets;
using System.Text.Json;

namespace HassConnect.HomeAssistant;

public sealed partial class HaClient
{
    private static async Task<IReadOnlyList<MediaBrowseItem>> AddMusicAssistantTrackDetailsAsync(
        HaWebSocket socket, string entityId, string query, IReadOnlyList<MediaBrowseItem> items, CancellationToken ct)
    {
        var trackIds = FindAmbiguousTrackIds(items);
        if (trackIds.Count == 0) return items;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        var token = deadline.Token;
        try
        {
            await socket.SendAsync(new { id = 2, type = "config/entity_registry/get", entity_id = entityId }, token)
                .ConfigureAwait(false);
            var entity = await socket.ReadResultAsync(2, token).ConfigureAwait(false);
            if (StringProperty(entity, "platform") != "music_assistant" ||
                StringProperty(entity, "config_entry_id") is not { Length: > 0 } entryId)
                return items;

            await socket.SendAsync(new
            {
                id = 3,
                type = "call_service",
                domain = "music_assistant",
                service = "search",
                return_response = true,
                service_data = new { config_entry_id = entryId, name = query, media_type = new[] { "track" }, limit = 15 }
            }, token).ConfigureAwait(false);
            var response = await socket.ReadResultAsync(3, token, maximumMessageBytes: MaximumBrowseMessageBytes)
                .ConfigureAwait(false);
            return ApplyMusicAssistantTrackDetails(items, trackIds, response);
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or WebSocketException
            or InvalidDataException or InvalidOperationException or JsonException)
        {
            // Metadata is optional on older servers and for accounts without registry access.
            ct.ThrowIfCancellationRequested();
            return items;
        }
    }

    internal static HashSet<string> FindAmbiguousTrackIds(IReadOnlyList<MediaBrowseItem> items) =>
        items.Where(item => item.MediaClass == "track" && item.CanPlay && !string.IsNullOrWhiteSpace(item.ContentId))
            .GroupBy(item => item.Title.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Select(item => item.ContentId!).Distinct(StringComparer.Ordinal).ToArray())
            .Where(ids => ids.Length > 1)
            .SelectMany(ids => ids)
            .ToHashSet(StringComparer.Ordinal);

    internal static IReadOnlyList<MediaBrowseItem> ApplyMusicAssistantTrackDetails(
        IReadOnlyList<MediaBrowseItem> items, HashSet<string> trackIds, JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object ||
            !result.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.Object ||
            !response.TryGetProperty("tracks", out var tracks) || tracks.ValueKind != JsonValueKind.Array)
            return items;

        var detailsById = new Dictionary<string, MediaTrackDetails>(StringComparer.Ordinal);
        foreach (var track in tracks.EnumerateArray())
        {
            if (StringProperty(track, "uri") is not { } uri || !trackIds.Contains(uri)) continue;
            var album = track.TryGetProperty("album", out var value) ? value : default;
            var name = ReadTrackDetail(album, "name");
            var edition = ReadTrackDetail(album, "version");
            var version = ReadTrackDetail(track, "version");
            if (name is not null || edition is not null || version is not null)
                detailsById.TryAdd(uri, new(name, edition, version));
        }

        return items.Select(item => item.MediaClass == "track" && item.ContentId is { } id &&
            detailsById.TryGetValue(id, out var details) ? item with { TrackDetails = details } : item).ToArray();
    }

    private static string? ReadTrackDetail(JsonElement element, string property)
    {
        var text = StringProperty(element, property)?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}
