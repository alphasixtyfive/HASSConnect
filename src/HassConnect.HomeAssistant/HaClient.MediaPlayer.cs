using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using HassConnect.Core;

namespace HassConnect.HomeAssistant;

public sealed partial class HaClient
{
    private const int MaximumBrowseMessageBytes = 4 * 1024 * 1024;

    public async Task<MediaPlayerState?> GetMediaPlayerStateAsync(string entityId, CancellationToken ct)
    {
        ValidateMediaPlayerId(entityId);
        var item = await ReadEntityAsync(entityId, ct).ConfigureAwait(false);
        return item is { } entity ? ReadMediaPlayerState(entityId, entity) : null;
    }

    // Only the player window needs queue details. Keep tray status reads to one request.
    public async Task<MediaPlayerState?> GetPlaybackStateAsync(string entityId, MediaPlayerState? previous, CancellationToken ct)
    {
        var state = await GetMediaPlayerStateAsync(entityId, ct).ConfigureAwait(false);
        if (state is not { IsLiveRadio: true, MusicAssistantQueueId.Length: > 0 }) return state;

        // Queue edits can leave the station URI unchanged. Recheck periodically, not on every poll.
        var now = DateTimeOffset.UtcNow;
        if (previous?.EntityId == entityId && previous.MusicAssistantQueueId == state.MusicAssistantQueueId &&
            previous.ContentId == state.ContentId && now - previous.QueueCheckedAt < TimeSpan.FromSeconds(15))
            return state with { QueueSize = previous.QueueSize, QueueCheckedAt = previous.QueueCheckedAt };

        var size = await GetRadioQueueSizeAsync(state, ct).ConfigureAwait(false);
        return state with { QueueSize = size, QueueCheckedAt = now };
    }

    private async Task<int?> GetRadioQueueSizeAsync(MediaPlayerState state, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var request = Authorized(HttpMethod.Post, "api/services/music_assistant/get_queue?return_response");
            request.Content = JsonContent.Create(new { entity_id = state.EntityId });
            using var response = await _http.SendAsync(request, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            var result = await response.Content.ReadFromJsonAsync<JsonElement>(deadline.Token).ConfigureAwait(false);
            if (result.ValueKind != JsonValueKind.Object ||
                !result.TryGetProperty("service_response", out var queues) || queues.ValueKind != JsonValueKind.Object ||
                !queues.TryGetProperty(state.EntityId, out var queue) || BooleanProperty(queue, "active") != true ||
                StringProperty(queue, "queue_id") != state.MusicAssistantQueueId) return null;
            return NumberProperty(queue, "items");
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or JsonException)
        {
            // A missing or slow queue service must not take the player offline.
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    public Task InvokeMediaPlayerAsync(string entityId, MediaPlayerCommand command, CancellationToken ct)
    {
        ValidateMediaPlayerId(entityId);
        ArgumentNullException.ThrowIfNull(command);
        var entity = new { entity_id = entityId };
        (string Service, object Data) action = command.Action switch
        {
            MediaPlayerAction.Play => ("media_play", entity),
            MediaPlayerAction.Pause => ("media_pause", entity),
            MediaPlayerAction.Stop => ("media_stop", entity),
            MediaPlayerAction.Previous => ("media_previous_track", entity),
            MediaPlayerAction.Next => ("media_next_track", entity),
            MediaPlayerAction.Seek when double.IsFinite(command.Number) && command.Number >= 0 =>
                ("media_seek", new { entity.entity_id, seek_position = command.Number }),
            MediaPlayerAction.SetVolume when command.Number is >= 0 and <= 1 =>
                ("volume_set", new { entity.entity_id, volume_level = command.Number }),
            MediaPlayerAction.Mute => ("volume_mute", new { entity.entity_id, is_volume_muted = command.Enabled }),
            MediaPlayerAction.VolumeUp => ("volume_up", entity),
            MediaPlayerAction.VolumeDown => ("volume_down", entity),
            MediaPlayerAction.TurnOn => ("turn_on", entity),
            MediaPlayerAction.TurnOff => ("turn_off", entity),
            MediaPlayerAction.SelectSource when !string.IsNullOrWhiteSpace(command.Text) =>
                ("select_source", new { entity.entity_id, source = command.Text }),
            MediaPlayerAction.SelectSoundMode when !string.IsNullOrWhiteSpace(command.Text) =>
                ("select_sound_mode", new { entity.entity_id, sound_mode = command.Text }),
            MediaPlayerAction.Shuffle => ("shuffle_set", new { entity.entity_id, shuffle = command.Enabled }),
            MediaPlayerAction.Repeat when command.Text is "off" or "one" or "all" =>
                ("repeat_set", new { entity.entity_id, repeat = command.Text }),
            _ => throw new ArgumentException("Choose a valid media player action and value.", nameof(command))
        };
        return InvokeServiceAsync("media_player", action.Service, action.Data, ct);
    }

    public Task PlayMediaAsync(string entityId, MediaBrowseItem item, CancellationToken ct)
    {
        ValidateMediaPlayerId(entityId);
        if (!item.CanPlay || string.IsNullOrWhiteSpace(item.ContentId) || string.IsNullOrWhiteSpace(item.ContentType))
            throw new ArgumentException("Choose a playable item.", nameof(item));
        return InvokeServiceAsync("media_player", "play_media", new
        {
            entity_id = entityId,
            media_content_id = item.ContentId,
            media_content_type = item.ContentType
        }, ct);
    }

    public Task<MediaBrowseFolder> BrowseMediaAsync(string entityId, MediaBrowseItem? folder, CancellationToken ct)
    {
        var request = CreateMediaBrowseRequest(entityId, folder);
        return UseMediaWebSocketAsync(async (socket, token) =>
        {
            var result = await ReadMediaResultAsync(socket, request, token).ConfigureAwait(false);
            return ReadMediaBrowseFolder(result);
        }, ct);
    }

    public Task<IReadOnlyList<MediaBrowseItem>> SearchMediaAsync(string entityId, MediaBrowseItem? folder,
        string query, CancellationToken ct)
    {
        var request = CreateMediaSearchRequest(entityId, folder, query);
        return UseMediaWebSocketAsync(async (socket, token) =>
        {
            var result = await ReadMediaResultAsync(socket, request, token, allowUnsupported: true).ConfigureAwait(false);
            var items = ReadMediaSearchResults(result);
            return folder?.IsMediaSource == true ? items
                : await AddMusicAssistantTrackDetailsAsync(socket, entityId, query.Trim(), items, ct).ConfigureAwait(false);
        }, ct);
    }

    private async Task<T> UseMediaWebSocketAsync<T>(Func<HaWebSocket, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_http.Timeout);
        var token = deadline.Token;
        await using var socket = await HaWebSocket.ConnectAsync(_http.BaseAddress!, _token, token).ConfigureAwait(false);
        return await read(socket, token).ConfigureAwait(false);
    }

    private static async Task<JsonElement> ReadMediaResultAsync(HaWebSocket socket, object request,
        CancellationToken token, bool allowUnsupported = false)
    {
        await socket.SendAsync(request, token).ConfigureAwait(false);
        return await socket.ReadResultAsync(1, token, maximumMessageBytes: MaximumBrowseMessageBytes,
            allowUnsupported: allowUnsupported).ConfigureAwait(false);
    }

    internal static object CreateMediaBrowseRequest(string entityId, MediaBrowseItem? folder)
    {
        ValidateMediaPlayerId(entityId);
        if (folder is null) return new { id = 1, type = "media_player/browse_media", entity_id = entityId };
        if (!folder.CanExpand || folder.ContentId is null || folder.ContentType is null)
            throw new ArgumentException("Choose a folder to browse.", nameof(folder));
        return new
        {
            id = 1, type = "media_player/browse_media", entity_id = entityId,
            media_content_id = folder.ContentId, media_content_type = folder.ContentType
        };
    }

    internal static object CreateMediaSearchRequest(string entityId, MediaBrowseItem? folder, string query)
    {
        ValidateMediaPlayerId(entityId);
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var searchQuery = query.Trim();
        if (folder is null)
            return new { id = 1, type = "media_player/search_media", entity_id = entityId, search_query = searchQuery };
        if (folder.ContentId is null || folder.ContentType is null)
            throw new ArgumentException("Choose a folder to search.", nameof(folder));
        if (folder.IsMediaSource)
            return new { id = 1, type = "media_source/search_media", media_content_id = folder.ContentId, search_query = searchQuery };
        return new
        {
            id = 1,
            type = "media_player/search_media",
            entity_id = entityId,
            search_query = searchQuery,
            media_content_id = folder.ContentId,
            media_content_type = folder.ContentType
        };
    }

    internal static MediaBrowseFolder ReadMediaBrowseFolder(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Home Assistant did not return a media folder.");
        var items = result.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array
            ? ReadMediaItems(children)
            : [];
        return new(StringProperty(result, "title") ?? "", items, Math.Max(0, NumberProperty(result, "not_shown") ?? 0),
            BooleanProperty(result, "can_search"));
    }

    internal static IReadOnlyList<MediaBrowseItem> ReadMediaSearchResults(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object || !response.TryGetProperty("result", out var result) ||
            result.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Home Assistant did not return media search results.");
        return ReadMediaItems(result);
    }

    private static List<MediaBrowseItem> ReadMediaItems(JsonElement array)
    {
        var items = new List<MediaBrowseItem>();
        foreach (var child in array.EnumerateArray())
        {
            var title = StringProperty(child, "title");
            if (string.IsNullOrWhiteSpace(title)) continue;
            var id = StringProperty(child, "media_content_id");
            var type = StringProperty(child, "media_content_type");
            var canExpand = id is not null && type is not null && BooleanProperty(child, "can_expand") == true;
            var canPlay = !string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(type) &&
                BooleanProperty(child, "can_play") == true;
            if (canExpand || canPlay)
                items.Add(new(title, id, type, StringProperty(child, "media_class"), canExpand, canPlay,
                    StringProperty(child, "thumbnail"), StringProperty(child, "children_media_class")));
        }
        return items;
    }

    internal static MediaPlayerState ReadMediaPlayerState(string entityId, JsonElement item)
    {
        if (StringProperty(item, "entity_id") != entityId || StringProperty(item, "state") is not { } state)
            throw new InvalidDataException("Home Assistant did not return the selected media player.");
        var attributes = EntityAttributes(item);
        var name = StringProperty(attributes, "friendly_name");
        var updatedAt = StringProperty(attributes, "media_position_updated_at");
        var duration = MediaNumber(attributes, "media_duration");
        var position = MediaNumber(attributes, "media_position");
        var volume = MediaNumber(attributes, "volume_level");
        return new(entityId, string.IsNullOrWhiteSpace(name) ? entityId : name, state,
            (MediaPlayerFeatures)Math.Max(0, NumberProperty(attributes, "supported_features") ?? 0))
        {
            DeviceClass = StringProperty(attributes, "device_class"),
            ContentId = StringProperty(attributes, "media_content_id"),
            ContentType = StringProperty(attributes, "media_content_type"),
            MusicAssistantQueueId = StringProperty(attributes, "app_id") == "music_assistant"
                ? StringProperty(attributes, "active_queue") : null,
            Title = StringProperty(attributes, "media_title"),
            Artist = StringProperty(attributes, "media_artist") ?? StringProperty(attributes, "media_album_artist"),
            Album = StringProperty(attributes, "media_album_name"),
            SeriesTitle = StringProperty(attributes, "media_series_title"),
            Channel = StringProperty(attributes, "media_channel"),
            AppName = StringProperty(attributes, "app_name"),
            Artwork = StringProperty(attributes, "entity_picture"),
            LocalArtwork = StringProperty(attributes, "entity_picture_local"),
            Duration = duration is > 0 and <= int.MaxValue ? duration : null,
            Position = position is >= 0 and <= int.MaxValue ? position : null,
            PositionUpdatedAt = DateTimeOffset.TryParse(updatedAt, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var positionUpdatedAt) ? positionUpdatedAt : null,
            Volume = volume is >= 0 and <= 1 ? volume : null,
            IsMuted = BooleanProperty(attributes, "is_volume_muted"),
            Source = StringProperty(attributes, "source"),
            Sources = MediaChoices(attributes, "source_list"),
            SoundMode = StringProperty(attributes, "sound_mode"),
            SoundModes = MediaChoices(attributes, "sound_mode_list"),
            Shuffle = BooleanProperty(attributes, "shuffle"),
            Repeat = StringProperty(attributes, "repeat")
        };
    }

    private static IReadOnlyList<string> MediaChoices(JsonElement attributes, string property) =>
        attributes.ValueKind == JsonValueKind.Object && attributes.TryGetProperty(property, out var values) &&
        values.ValueKind == JsonValueKind.Array
            ? values.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                .Select(value => value.GetString()!).Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.Ordinal).ToArray()
            : [];

    private static double? MediaNumber(JsonElement attributes, string property) =>
        attributes.ValueKind == JsonValueKind.Object && attributes.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number)
            ? number : null;

    private static bool? BooleanProperty(JsonElement attributes, string property) =>
        attributes.ValueKind == JsonValueKind.Object && attributes.TryGetProperty(property, out var value) &&
        value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    private static void ValidateMediaPlayerId(string entityId)
    {
        if (QuickActionPolicy.AllowedOperations(entityId).Contains(QuickActionPolicy.OpenMediaPlayer)) return;
        throw new ArgumentException("Choose a Home Assistant media player.", nameof(entityId));
    }
}
