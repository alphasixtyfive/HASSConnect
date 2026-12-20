using System.Net;
using System.Text.Json;
using HassConnect.Core;
using HassConnect.HomeAssistant;

namespace HassConnect.Tests;

public sealed class MediaPlayerTests
{
    private const string EntityId = "media_player.study";
    private static readonly Uri Server = new("https://ha.example/");

    [Fact]
    public async Task ReadsOnlyTheSelectedPlayerIncludingItsPlaybackCapabilities()
    {
        using var handler = new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/states/media_player.study", request.RequestUri?.AbsolutePath);
            Assert.Equal("test-token", request.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {
                      "entity_id": "media_player.study", "state": "playing",
                      "attributes": {
                        "friendly_name": "Study speakers", "supported_features": 131079, "device_class": "speaker",
                        "media_title": "Side A", "media_artist": "The Trio", "media_duration": 251,
                        "media_position": 12.5, "media_position_updated_at": "2026-11-28T13:12:00+00:00",
                        "volume_level": 0.42, "is_volume_muted": false,
                        "entity_picture": "http://ha.example:8095/imageproxy",
                        "entity_picture_local": "/api/media_player_proxy/media_player.study?token=sample",
                        "source": "Line in", "source_list": ["Line in", null, "Radio", "Radio"]
                      }
                    }
                    """)
            });
        });
        using var client = new HaClient(Server, "test-token", handler);

        var state = Assert.IsType<MediaPlayerState>(await client.GetMediaPlayerStateAsync(EntityId, CancellationToken.None));
        Assert.Equal("Study speakers", state.Name);
        Assert.Equal("speaker", state.DeviceClass);
        Assert.Equal("Side A", state.Title);
        Assert.Equal("Side A", state.DisplayTitle);
        Assert.Equal("Radio channel", (state with { Title = " ", Channel = "Radio channel" }).DisplayTitle);
        Assert.Equal("The Trio", state.Artist);
        Assert.Equal(12.5, state.Position);
        Assert.Equal(DateTimeOffset.Parse("2026-11-28T13:12:00+00:00"), state.PositionUpdatedAt);
        Assert.Equal(0.42, state.Volume);
        Assert.False(state.IsMuted);
        Assert.Equal("/api/media_player_proxy/media_player.study?token=sample", state.LocalArtwork);
        Assert.Equal("http://ha.example:8095/imageproxy", state.Artwork);
        Assert.Equal(["Line in", "Radio"], state.Sources);
        Assert.True(state.Supports(MediaPlayerFeatures.BrowseMedia | MediaPlayerFeatures.Seek));
        Assert.False(state.Supports(MediaPlayerFeatures.PlayMedia));
    }

    [Theory]
    [InlineData("music", "library://radio/42", null, true)]
    [InlineData("music", "media-source://radio_browser/station-id", null, true)]
    [InlineData("radio", "https://example.com/live", null, true)]
    [InlineData("music", "library://track/42", null, false)]
    [InlineData("music", "https://radio/stream", null, false)]
    [InlineData("music", "https://example.com/radio/42", null, false)]
    [InlineData("music", null, null, false)]
    [InlineData("radio", "library://radio/42", 180, false)]
    public void RecognizesStationsWithoutGuessingFromNamesOrMissingDuration(
        string type, string? id, int? duration, bool radio)
    {
        var player = new MediaPlayerState(EntityId, "Radio", "playing", MediaPlayerFeatures.NextTrack)
        {
            ContentType = type, ContentId = id, Duration = duration, Title = "Radio", Source = "Radio"
        };

        Assert.Equal(radio, player.IsLiveRadio);
        Assert.Equal(!radio, player.CanUseQueueControls);
    }

    [Theory]
    [InlineData("playing", 1, false)]
    [InlineData("buffering", 1, false)]
    [InlineData("paused", 1, false)]
    [InlineData("idle", 1, false)]
    [InlineData("playing", 3, true)]
    public async Task ChecksTheActiveMusicAssistantQueueOnlyForRadioControls(string playback, int items, bool enabled)
    {
        var id = "library://radio/42";
        var reads = 0;
        using var handler = new Handler(async request =>
        {
            if (request.Method == HttpMethod.Get)
                return PlayerResponse(playback, id);

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/services/music_assistant/get_queue?return_response", request.RequestUri?.PathAndQuery);
            Assert.Equal("test-token", request.Headers.Authorization?.Parameter);
            Assert.Equal("""{"entity_id":"media_player.study"}""", await request.Content!.ReadAsStringAsync());
            reads++;
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""
                    { "service_response": { "media_player.study": { "active": true, "queue_id": "speaker", "items": {{items}} } } }
                    """)
            };
        });
        using var client = new HaClient(Server, "test-token", handler);

        await client.GetMediaPlayerStateAsync(EntityId, CancellationToken.None);
        Assert.Equal(0, reads);
        var state = (await client.GetPlaybackStateAsync(EntityId, null, CancellationToken.None))!;
        Assert.True(state.IsLiveRadio);
        Assert.Equal(enabled, state.CanUseQueueControls);
        Assert.True(state.Supports(MediaPlayerFeatures.Pause | MediaPlayerFeatures.Stop | MediaPlayerFeatures.VolumeSet));
        var refreshed = await client.GetPlaybackStateAsync(EntityId, state, CancellationToken.None);
        Assert.Equal(enabled, refreshed!.CanUseQueueControls);
        Assert.Equal(1, reads);

        // An external queue edit can leave the same station playing.
        items = enabled ? 1 : 2;
        var expired = refreshed with { QueueCheckedAt = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var edited = await client.GetPlaybackStateAsync(EntityId, expired, CancellationToken.None);
        Assert.Equal(!enabled, edited!.CanUseQueueControls);
        Assert.Equal(2, reads);

        id = "radio_browser://radio/station";
        var other = await client.GetPlaybackStateAsync(EntityId, edited, CancellationToken.None);
        Assert.True(other!.IsLiveRadio);
        Assert.Equal(3, reads);
        id = "library://track/42";
        var track = await client.GetPlaybackStateAsync(EntityId, other, CancellationToken.None);
        Assert.True(track!.CanUseQueueControls);
        Assert.Equal(3, reads);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.OK, "invalid json")]
    [InlineData(HttpStatusCode.OK, """{"service_response":{"media_player.study":{"active":true,"queue_id":"other","items":3}}}""")]
    public async Task KeepsRadioAvailableWithoutMatchingQueueDetails(HttpStatusCode status, string body)
    {
        using var handler = new Handler(request => Task.FromResult(request.Method == HttpMethod.Get
            ? PlayerResponse("playing", "library://radio/42")
            : new HttpResponseMessage(status) { Content = new StringContent(body) }));
        using var client = new HaClient(Server, "test-token", handler);

        var state = await client.GetPlaybackStateAsync(EntityId, null, CancellationToken.None);
        Assert.False(state!.CanUseQueueControls);
        Assert.True(state.Supports(MediaPlayerFeatures.Stop));
    }

    private static HttpResponseMessage PlayerResponse(string state, string id) => new(HttpStatusCode.OK)
    {
        Content = new StringContent($$"""
            {
              "entity_id": "media_player.study", "state": "{{state}}",
              "attributes": {
                "media_content_type": "music", "media_content_id": "{{id}}", "supported_features": 8320959,
                "app_id": "music_assistant", "active_queue": "speaker", "shuffle": false, "repeat": "off"
              }
            }
            """)
    };

    [Fact]
    public async Task TreatsARemovedPlayerAsMissing()
    {
        using var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var client = new HaClient(Server, "test-token", handler);

        Assert.Null(await client.GetMediaPlayerStateAsync(EntityId, CancellationToken.None));
    }

    [Fact]
    public async Task OpensThePopupLocallyAndKeepsItOutOfCameraActions()
    {
        using var client = new HaClient(Server, "test-token");
        var tile = QuickActionPolicy.Create(EntityId, "Study speakers", null, QuickActionPolicy.OpenMediaPlayer);

        Assert.False(QuickActionPolicy.CanShowOnCamera(tile.Operation));
        await Assert.ThrowsAsync<ArgumentException>(() => client.InvokeQuickActionAsync(tile, CancellationToken.None));
    }

    [Fact]
    public void DistinguishesExpandablePlayableAndUnsupportedItemsFromTheBrowseResponse()
    {
        using var response = JsonDocument.Parse("""
            {
              "title": "Library", "not_shown": 2, "can_search": true,
              "children": [
                {"title":"Albums","media_content_id":"albums","media_content_type":"directory","children_media_class":"album","can_expand":true,"can_play":false},
                {"title":"Playlist","media_content_id":"playlist:42","media_content_type":"playlist","can_expand":true,"can_play":true},
                {"title":"Track","media_content_id":"track:17","media_content_type":"music","media_class":"track",
                 "thumbnail":"https://art.example/track.jpg","can_play":true},
                {"title":"Broken","media_content_type":"music","can_play":true}
              ]
            }
            """);

        var library = HaClient.ReadMediaBrowseFolder(response.RootElement);
        Assert.Equal(2, library.HiddenCount);
        Assert.True(library.CanSearch);
        Assert.Collection(library.Items,
            item =>
            {
                Assert.True(item.CanExpand);
                Assert.False(item.CanPlay);
                Assert.Equal("album", item.ChildrenMediaClass);
            },
            item => { Assert.True(item.CanExpand); Assert.True(item.CanPlay); },
            item =>
            {
                Assert.False(item.CanExpand);
                Assert.True(item.CanPlay);
                Assert.Equal("track", item.MediaClass);
                Assert.Equal("https://art.example/track.jpg", item.Thumbnail);
            });
    }

    [Fact]
    public void BrowseRequestsUseNoRootIdentifierAndPreserveNestedIdentifiers()
    {
        var root = JsonSerializer.SerializeToElement(HaClient.CreateMediaBrowseRequest(EntityId, null));
        Assert.Equal("media_player/browse_media", root.GetProperty("type").GetString());
        Assert.Equal(EntityId, root.GetProperty("entity_id").GetString());
        Assert.False(root.TryGetProperty("media_content_id", out _));
        Assert.False(root.TryGetProperty("media_content_type", out _));

        var nested = JsonSerializer.SerializeToElement(HaClient.CreateMediaBrowseRequest(EntityId,
            new("Local media", "media-source://media_source/local/Music & audio", "directory", "directory", true, false)));
        Assert.Equal("media-source://media_source/local/Music & audio", nested.GetProperty("media_content_id").GetString());
        Assert.Equal("directory", nested.GetProperty("media_content_type").GetString());
    }

    [Theory]
    [InlineData("media-source://camera", "app", "app", null)]
    [InlineData("media-source://synology_dsm/Photos", "app", "app", null)]
    [InlineData("photo:1", "image", "url", null)]
    [InlineData("asset:1", null, "image/jpeg", null)]
    [InlineData("clips", "directory", "directory", "video")]
    public void SpeakersHideVisualMediaAndVisualOnlySources(string id, string? kind, string contentType, string? childrenKind)
    {
        var item = new MediaBrowseItem("Visual media", id, contentType, kind, true, true, ChildrenMediaClass: childrenKind);
        var speakerItem = item.ForSpeaker();
        Assert.False(speakerItem.CanPlay);
        Assert.False(speakerItem.CanExpand);
        Assert.True(item.CanPlay);
    }

    [Theory]
    [InlineData("media-source://media_source", "app", "app")]
    [InlineData("media-source://radio_browser", "app", "app")]
    [InlineData("track:2", "track", "audio/flac")]
    [InlineData("episode:3", "episode", "audio/mpeg")]
    public void SpeakersKeepAudioAndMixedSourcesWithArtwork(string id, string kind, string contentType)
    {
        var item = new MediaBrowseItem("Media", id, contentType, kind, true, true, "/artwork.jpg");
        Assert.Same(item, item.ForSpeaker());
    }

    [Fact]
    public void RoutesSearchToTheProviderAndPreservesScope()
    {
        var root = JsonSerializer.SerializeToElement(HaClient.CreateMediaSearchRequest(EntityId, null, "  Side A  "));
        Assert.Equal("media_player/search_media", root.GetProperty("type").GetString());
        Assert.Equal(EntityId, root.GetProperty("entity_id").GetString());
        Assert.Equal("Side A", root.GetProperty("search_query").GetString());
        Assert.False(root.TryGetProperty("media_content_id", out _));
        Assert.False(root.TryGetProperty("media_content_type", out _));

        var folder = new MediaBrowseItem("Albums", "album:42", "album", "album", true, false);
        var scoped = JsonSerializer.SerializeToElement(HaClient.CreateMediaSearchRequest(EntityId, folder, "Side A"));
        Assert.Equal("media_player/search_media", scoped.GetProperty("type").GetString());
        Assert.Equal("album:42", scoped.GetProperty("media_content_id").GetString());
        Assert.Equal("album", scoped.GetProperty("media_content_type").GetString());

        const string sourceId = "media-source://radio_browser/Music & audio";
        var source = JsonSerializer.SerializeToElement(HaClient.CreateMediaSearchRequest(EntityId,
            folder with { ContentId = sourceId }, "Side A"));
        Assert.Equal("media_source/search_media", source.GetProperty("type").GetString());
        Assert.Equal(sourceId, source.GetProperty("media_content_id").GetString());
        Assert.False(source.TryGetProperty("entity_id", out _));
        Assert.False(source.TryGetProperty("media_content_type", out _));
    }

    [Fact]
    public void ParsesProviderResultsWithTheSameItemContractAsBrowse()
    {
        using var response = JsonDocument.Parse("""
            {"result":[
              null,
              {"title":"Side A","media_content_id":"track:17","media_content_type":"music","media_class":"track","can_play":true},
              {"title":"Albums","media_content_id":"albums","media_content_type":"album","can_expand":true},
              {"title":"Missing content ID","media_content_type":"music","can_play":true}
            ]}
            """);
        var results = HaClient.ReadMediaSearchResults(response.RootElement);
        Assert.Collection(results,
            item => { Assert.Equal("track:17", item.ContentId); Assert.True(item.CanPlay); },
            item => { Assert.Equal("albums", item.ContentId); Assert.True(item.CanExpand); });
    }

    [Fact]
    public void DistinguishesSameTitleTrackVersionsByExactMediaId()
    {
        var items = new MediaBrowseItem[]
        {
            new("Same song", "library://track/1", "track", "track", false, true),
            new("Same song", "library://track/2", "track", "track", false, true),
            new("Same song", "library://album/1", "album", "album", true, true),
            new("Another song", "library://track/3", "track", "track", false, true),
            new("Another song", "library://track/3", "track", "track", false, true)
        };
        var trackIds = HaClient.FindAmbiguousTrackIds(items);
        Assert.True(trackIds.SetEquals(["library://track/1", "library://track/2"]));

        using var response = JsonDocument.Parse("""
            {"response":{"tracks":[
              {"name":"Same song","uri":"library://track/2","version":"Live","album":{"name":"Concerts","version":"Expanded"}},
              {"name":"Same song","uri":"other://track/1","version":"Unrelated"},
              {"name":"Same song","uri":"library://track/1","version":" ","album":{"name":"Original album","version":""}},
              {"name":"Another song","uri":"library://track/3","version":"Acoustic"}
            ]}}
            """);

        var enriched = HaClient.ApplyMusicAssistantTrackDetails(items, trackIds, response.RootElement);
        Assert.Equal(items.Select(item => item.ContentId), enriched.Select(item => item.ContentId));
        Assert.Equal(new MediaTrackDetails("Original album", null, null), enriched[0].TrackDetails);
        Assert.Equal(new MediaTrackDetails("Concerts", "Expanded", "Live"), enriched[1].TrackDetails);
        Assert.Same(items[2], enriched[2]);
        Assert.Same(items[3], enriched[3]);
        Assert.Same(items[4], enriched[4]);
    }

    [Fact]
    public void KeepsSearchResultsWhenTheServiceProvidesNoMetadata()
    {
        var items = new MediaBrowseItem[]
        {
            new("Same song", "library://track/1", "track", "track", false, true),
            new("Same song", "library://track/2", "track", "track", false, true)
        };
        using var response = JsonDocument.Parse("""{"response":null}""");
        Assert.Same(items, HaClient.ApplyMusicAssistantTrackDetails(items,
            HaClient.FindAmbiguousTrackIds(items), response.RootElement));
    }

    [Fact]
    public async Task SendsTheLibrarySelectionBackToHomeAssistantForPlayback()
    {
        const string id = "media-source://media_source/local/Side A.mp3";
        using var handler = new Handler(async request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/services/media_player/play_media", request.RequestUri?.AbsolutePath);
            using var data = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var body = data.RootElement;
            Assert.Equal(EntityId, body.GetProperty("entity_id").GetString());
            Assert.Equal(id, body.GetProperty("media_content_id").GetString());
            Assert.Equal("audio/mpeg", body.GetProperty("media_content_type").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HaClient(Server, "test-token", handler);

        await client.PlayMediaAsync(EntityId, new("Side A", id, "audio/mpeg", "music", false, true), CancellationToken.None);
    }

    [Theory]
    [InlineData(MediaPlayerAction.Mute, "volume_mute", "{\"is_volume_muted\":true}")]
    [InlineData(MediaPlayerAction.Shuffle, "shuffle_set", "{\"shuffle\":true}")]
    [InlineData(MediaPlayerAction.Seek, "media_seek", "{\"seek_position\":52.5}")]
    [InlineData(MediaPlayerAction.SetVolume, "volume_set", "{\"volume_level\":0.32}")]
    [InlineData(MediaPlayerAction.SelectSource, "select_source", "{\"source\":\"Line in\"}")]
    [InlineData(MediaPlayerAction.Repeat, "repeat_set", "{\"repeat\":\"all\"}")]
    public async Task SendsCommandsWithHomeAssistantServiceArguments(MediaPlayerAction action, string service, string payload)
    {
        using var handler = new Handler(async request =>
        {
            Assert.Equal($"/api/services/media_player/{service}", request.RequestUri?.AbsolutePath);
            using var data = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            using var expected = JsonDocument.Parse(payload);
            Assert.Equal(EntityId, data.RootElement.GetProperty("entity_id").GetString());
            foreach (var property in expected.RootElement.EnumerateObject())
                Assert.True(JsonElement.DeepEquals(property.Value, data.RootElement.GetProperty(property.Name)));
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HaClient(Server, "test-token", handler);
        var number = action == MediaPlayerAction.SetVolume ? 0.32 : 52.5;

        await client.InvokeMediaPlayerAsync(EntityId,
            new(action, number, action == MediaPlayerAction.Repeat ? "all" : "Line in", Enabled: true),
            CancellationToken.None);
    }

    [Theory]
    [InlineData("http://ha.example:8123/", "/api/media_player_proxy/media_player.study", true)]
    [InlineData("http://ha.example:8123/", "http://ha.example:8095/imageproxy", false)]
    [InlineData("https://ha.example/", "https://covers.example/album", false)]
    public async Task DownloadsArtworkAndSendsAuthorizationOnlyToThePairedOrigin(string server, string image, bool authorized)
    {
        byte[] webp = "RIFF....WEBP"u8.ToArray();
        using var handler = new Handler(request =>
        {
            Assert.Equal(authorized ? "test-token" : null, request.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(webp) });
        });
        using var client = new HaClient(new Uri(server), "test-token", handler);

        Assert.Equal(webp, await client.DownloadMediaArtworkAsync(image, CancellationToken.None));
    }

    [Fact]
    public async Task DropsAuthorizationOnArtworkRedirectsToAnotherOrigin()
    {
        var calls = 0;
        using var handler = new Handler(request =>
        {
            if (++calls == 1)
            {
                Assert.Equal("test-token", request.Headers.Authorization?.Parameter);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
                {
                    Headers = { Location = new("https://covers.example/album") }
                });
            }
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("covers.example", request.RequestUri?.Host);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([255, 216, 255]) });
        });
        using var client = new HaClient(Server, "test-token", handler);

        Assert.Equal(3, (await client.DownloadMediaArtworkAsync("/cover", CancellationToken.None)).Length);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("https://ha.example/", "http://ha.example/art")]
    [InlineData("http://ha.example:8123/", "http://other.example/art")]
    [InlineData("https://ha.example/", "file:///C:/art.jpg")]
    public async Task RejectsUntrustedArtworkAddresses(string server, string image)
    {
        using var handler = new Handler(_ => throw new InvalidOperationException("Unexpected HTTP request."));
        using var client = new HaClient(new Uri(server), "test-token", handler);

        await Assert.ThrowsAsync<InvalidDataException>(() => client.DownloadMediaArtworkAsync(image, CancellationToken.None));
    }

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request);
    }
}
