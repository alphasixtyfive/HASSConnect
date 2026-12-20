namespace HassConnect.HomeAssistant;

[Flags]
public enum MediaPlayerFeatures
{
    None = 0,
    Pause = 1,
    Seek = 2,
    VolumeSet = 4,
    VolumeMute = 8,
    PreviousTrack = 16,
    NextTrack = 32,
    TurnOn = 128,
    TurnOff = 256,
    PlayMedia = 512,
    VolumeStep = 1024,
    SelectSource = 2048,
    Stop = 4096,
    Play = 16384,
    ShuffleSet = 32768,
    SelectSoundMode = 65536,
    BrowseMedia = 131072,
    RepeatSet = 262144,
    SearchMedia = 4194304
}

public sealed record MediaPlayerState(string EntityId, string Name, string State, MediaPlayerFeatures Features)
{
    public string? DeviceClass { get; init; }
    public string? ContentId { get; init; }
    public string? ContentType { get; init; }
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? SeriesTitle { get; init; }
    public string? Channel { get; init; }
    public string? AppName { get; init; }
    public string? Artwork { get; init; }
    public string? LocalArtwork { get; init; }
    public double? Duration { get; init; }
    public double? Position { get; init; }
    public DateTimeOffset? PositionUpdatedAt { get; init; }
    public double? Volume { get; init; }
    public bool? IsMuted { get; init; }
    public string? Source { get; init; }
    public IReadOnlyList<string> Sources { get; init; } = [];
    public string? SoundMode { get; init; }
    public IReadOnlyList<string> SoundModes { get; init; } = [];
    public bool? Shuffle { get; init; }
    public string? Repeat { get; init; }
    internal string? MusicAssistantQueueId { get; init; }
    internal int? QueueSize { get; init; }
    internal DateTimeOffset QueueCheckedAt { get; init; }

    public string? DisplayTitle =>
        new[] { Title, Channel, AppName, Source }.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    // Music Assistant reports stations as music. Its URIs use provider://media_type/item_id.
    public bool IsLiveRadio => State is ("playing" or "buffering" or "paused" or "idle" or "on") && Duration is null &&
        (ContentType is "radio" or "radio_station" ||
         ContentId?.StartsWith("media-source://radio_browser/", StringComparison.Ordinal) == true ||
         ContentId?.StartsWith("library://radio/", StringComparison.Ordinal) == true ||
         MusicAssistantQueueId is { Length: > 0 } && IsRadioProviderUri(ContentId));

    public bool CanUseQueueControls => !IsLiveRadio || QueueSize > 1;

    private static bool IsRadioProviderUri(string? id)
    {
        if (id is null) return false;
        var separator = id.IndexOf("://", StringComparison.Ordinal);
        return separator > 0 && !id.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !id.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            id.AsSpan(separator + 3).StartsWith("radio/", StringComparison.Ordinal);
    }

    public bool Supports(MediaPlayerFeatures feature) => (Features & feature) == feature;
}

public enum MediaPlayerAction
{
    Play, Pause, Stop, Previous, Next, Seek, SetVolume, Mute, VolumeUp, VolumeDown,
    TurnOn, TurnOff, SelectSource, SelectSoundMode, Shuffle, Repeat
}

public sealed record MediaPlayerCommand(MediaPlayerAction Action, double Number = 0, string? Text = null, bool Enabled = false);

public sealed record MediaBrowseItem(string Title, string? ContentId, string? ContentType, string? MediaClass,
    bool CanExpand, bool CanPlay, string? Thumbnail = null, string? ChildrenMediaClass = null)
{
    private const string MediaSourcePrefix = "media-source://";

    public MediaTrackDetails? TrackDetails { get; init; }

    public bool IsMediaSource => ContentId?.StartsWith(MediaSourcePrefix, StringComparison.Ordinal) == true;

    public MediaBrowseItem ForSpeaker()
    {
        var visual = IsVisual(MediaClass) || IsVisual(ContentType) || IsVisual(ChildrenMediaClass) || IsVisualMediaSource();
        return visual ? this with { CanExpand = false, CanPlay = false } : this;
    }

    private bool IsVisualMediaSource()
    {
        // The source index labels these photo and video integrations as generic apps.
        if (ContentId is not { } id || !IsMediaSource) return false;
        var separator = id.IndexOf('/', MediaSourcePrefix.Length);
        var domain = separator < 0 ? id[MediaSourcePrefix.Length..] : id[MediaSourcePrefix.Length..separator];
        return domain is "ai_task" or "camera" or "frigate" or "image" or "image_upload" or "synology_dsm";
    }

    private static bool IsVisual(string? kind) => kind?.ToLowerInvariant() is "image" or "video" or "movie" or "tv_show" or "tvshow"
        || kind?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true
        || kind?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true;
}

public sealed record MediaTrackDetails(string? Album, string? AlbumEdition, string? Version);

public sealed record MediaBrowseFolder(string Title, IReadOnlyList<MediaBrowseItem> Items, int HiddenCount,
    bool? CanSearch = null);
