using System.Net;
using System.Text;
using System.Text.Json;
using HassConnect.Core;
using HassConnect.HomeAssistant;

namespace HassConnect.Tests;

public sealed class QuickActionTests
{
    [Theory]
    [InlineData("media_player.study", true)]
    [InlineData("camera.entry", true)]
    [InlineData("light.desk", false)]
    [InlineData("script.good_night", false)]
    [InlineData("camera.entry --shutdown", false)]
    [InlineData("media_player.", false)]
    public void DesktopLaunchAcceptsOnlyWindowTiles(string entityId, bool supported)
    {
        Assert.Equal(supported ? entityId : null, QuickActionLaunch.GetEntityId(["--open-tile", entityId]));
        Assert.Null(QuickActionLaunch.GetEntityId(["--open-tile", entityId, "--tray"]));
        Assert.Null(QuickActionLaunch.GetEntityId(["--open-tile"]));
    }

    [Theory]
    [InlineData("light.desk", "toggle")]
    [InlineData("light.desk", "brightness")]
    [InlineData("media_player.speakers", "volume")]
    [InlineData("media_player.speakers", "open_media_player")]
    [InlineData("fan.office", "turn_on")]
    [InlineData("input_boolean.away", "turn_off")]
    [InlineData("script.good_night", "run")]
    [InlineData("scene.evening", "run")]
    [InlineData("button.restart", "run")]
    [InlineData("cover.blinds", "toggle")]
    [InlineData("cover.blinds", "open_cover")]
    [InlineData("cover.blinds", "close_cover")]
    [InlineData("cover.blinds", "stop_cover")]
    public void AcceptsSupportedEntityActions(string entityId, string operation)
    {
        var action = QuickActionPolicy.Create(entityId, " Action ", "", operation);
        Assert.Equal("Action", action.Label);
        Assert.StartsWith("mdi:", action.Icon);
    }

    [Theory]
    [InlineData("sensor.temperature", "toggle")]
    [InlineData("light.desk", "run")]
    [InlineData("light.desk", "volume")]
    [InlineData("media_player.speakers", "brightness")]
    [InlineData("button.restart", "toggle")]
    [InlineData("cover.blinds", "turn_on")]
    [InlineData("light.desk/../../evil", "toggle")]
    public void RejectsUnsupportedOrMalformedActions(string entityId, string operation) =>
        Assert.Throws<ArgumentException>(() => QuickActionPolicy.Create(entityId, "Action", "mdi:star", operation));

    [Fact]
    public void CoverActionsRespectReportedCapabilities()
    {
        Assert.Equal([QuickActionPolicy.Toggle, QuickActionPolicy.OpenCover, QuickActionPolicy.CloseCover],
            QuickActionPolicy.AllowedOperations("cover.blinds", 3));
        Assert.Equal([QuickActionPolicy.Toggle, QuickActionPolicy.OpenCover, QuickActionPolicy.CloseCover,
            QuickActionPolicy.StopCover], QuickActionPolicy.AllowedOperations("cover.blinds", 11));
        Assert.Equal([QuickActionPolicy.OpenCover], QuickActionPolicy.AllowedOperations("cover.blinds", 1));
        Assert.Equal([QuickActionPolicy.CloseCover], QuickActionPolicy.AllowedOperations("cover.blinds", 2));
        Assert.Equal([QuickActionPolicy.StopCover], QuickActionPolicy.AllowedOperations("cover.blinds", 8));
        Assert.Empty(QuickActionPolicy.AllowedOperations("cover.blinds", 0));
        Assert.Empty(QuickActionPolicy.AllowedOperations("cover.blinds", -1));
    }

    [Theory]
    [InlineData("light.desk", "brightness", "off", 65, "on", 65)]
    [InlineData("light.desk", "brightness", "on", 0, "off", 0)]
    [InlineData("media_player.study", "volume", "playing", 0, "playing", 0)]
    [InlineData("media_player.study", "volume", "idle", 35, "idle", 35)]
    [InlineData("cover.blinds", "toggle", "closed", null, "opening", null)]
    public void PredictsStateForTheConfiguredAction(string entityId, string operation, string current,
        int? requestedLevel, string expectedState, int? expectedLevel)
    {
        var action = QuickActionPolicy.Create(entityId, "Tile", "", operation);
        var predicted = QuickActionState.Predict(action, new(current), requestedLevel);

        Assert.NotNull(predicted);
        Assert.Equal(expectedState, predicted.State);
        Assert.Equal(expectedLevel, predicted.LevelFor(operation));
    }

    [Fact]
    public void RejectsTooManyAndDuplicateActions()
    {
        var action = QuickActionPolicy.Create("light.desk", "Desk", "", QuickActionPolicy.Toggle);
        Assert.Throws<InvalidDataException>(() => QuickActionPolicy.ValidateCollection([action, action]));
        var actions = Enumerable.Range(0, QuickActionPolicy.MaximumActions)
            .Select(i => action with { EntityId = $"light.room_{i}" }).ToArray();
        Assert.Equal(actions, QuickActionPolicy.ValidateCollection(actions));
        Assert.Throws<InvalidDataException>(() => QuickActionPolicy.ValidateCollection([.. actions, action]));
        Assert.Equal(2, QuickActionPolicy.ValidateCollection(
            [action, action with { Operation = QuickActionPolicy.TurnOff }]).Count);
    }

    [Fact]
    public void ValidatesTileSizeIndependentlyOfItsAction()
    {
        var button = QuickActionPolicy.Create("light.desk", "Desk", "", QuickActionPolicy.Toggle, QuickActionSize.Wide);
        var slider = QuickActionPolicy.Create("media_player.study", "Study volume", "", QuickActionPolicy.Volume,
            QuickActionSize.Compact);
        Assert.Equal([button, slider], QuickActionPolicy.ValidateCollection([button, slider]));
        Assert.Throws<InvalidDataException>(() => QuickActionPolicy.ValidateCollection([button with { Size = (QuickActionSize)99 }]));
    }

    [Fact]
    public void CameraButtonPlacementSurvivesSettingsSerialization()
    {
        var tray = QuickActionPolicy.Create("cover.front_gate", "Open gate", null, QuickActionPolicy.OpenCover);
        var popup = tray with { CameraEntityId = "camera.front_gate" };
        var saved = JsonSerializer.Serialize(new Settings { QuickActions = [tray, popup] });
        var restored = JsonSerializer.Deserialize<Settings>(saved);

        Assert.NotNull(restored);
        Assert.Equal([tray, popup], QuickActionPolicy.ValidateCollection(restored.QuickActions));
        Assert.Throws<InvalidDataException>(() => QuickActionPolicy.ValidateCollection([popup, popup]));
    }

    [Theory]
    [InlineData("camera.front_gate", "view_camera", "camera.front_door")]
    [InlineData("light.desk", "brightness", "camera.front_gate")]
    [InlineData("cover.front_gate", "open_cover", "cover.front_gate")]
    public void RejectsInvalidCameraButtonPlacements(string entityId, string operation, string cameraEntityId) =>
        Assert.Throws<ArgumentException>(() =>
            QuickActionPolicy.Create(entityId, "Action", null, operation, cameraEntityId: cameraEntityId));

    [Fact]
    public async Task IgnoresMalformedStatesAndCoversWithoutUsableActions()
    {
        using var handler = new Handler(_ => Task.FromResult(Response("""
            [
              null,
              "not an entity",
              {"entity_id":"cover.unsupported","state":"closed","attributes":{"supported_features":0}},
              {"entity_id":"cover.unknown","state":"closed","attributes":{}},
              {"entity_id":"cover.invalid_features","state":"closed","attributes":{"supported_features":"3"}},
              {"entity_id":"cover.negative_features","state":"closed","attributes":{"supported_features":-1}},
              {"entity_id":"cover.stop_only","state":"open","attributes":{"supported_features":8}},
              {"entity_id":"light.valid","state":"off","attributes":{"friendly_name":"A very long friendly name that exceeds forty characters"}}
            ]
            """)));
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);

        var entities = await client.GetQuickActionEntitiesAsync(CancellationToken.None);

        Assert.Equal(2, entities.Count);
        Assert.Equal("light.valid", entities[0].EntityId);
        Assert.True(entities[0].Name.Length <= 40);
        Assert.Equal(new QuickActionEntity("cover.stop_only", "cover.stop_only", "mdi:blinds", "open", 8), entities[1]);
    }

    [Fact]
    public async Task RejectsMalformedEntityList()
    {
        using var handler = new Handler(_ => Task.FromResult(Response("{}")));
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetQuickActionEntitiesAsync(CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetQuickActionStatesAsync(
            ["light.desk"], CancellationToken.None));
    }

    [Fact]
    public async Task ReadsOnlyRequestedQuickActionStates()
    {
        var requests = 0;
        using var handler = new Handler(request =>
        {
            Interlocked.Increment(ref requests);
            Assert.Equal(HttpMethod.Get, request.Method);
            return Task.FromResult(request.RequestUri?.AbsolutePath switch
            {
                "/api/states/light.desk" => Response("""{"entity_id":"light.desk","state":"on"}"""),
                "/api/states/cover.gate" => Response("""{"entity_id":"cover.gate","state":"closed"}"""),
                "/api/states/switch.missing" => new HttpResponseMessage(HttpStatusCode.NotFound),
                _ => throw new InvalidOperationException("Unexpected entity request.")
            });
        });
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);

        var states = await client.GetQuickActionStatesAsync(
            ["light.desk", "cover.gate", "switch.missing", "light.desk"], CancellationToken.None);

        Assert.Equal(3, requests);
        Assert.Equal(2, states.Count);
        Assert.Equal("on", states["light.desk"].State);
        Assert.Equal("closed", states["cover.gate"].State);
        Assert.DoesNotContain("switch.missing", states.Keys);
    }

    [Fact]
    public async Task FullTrayBoundsConcurrentRequestsOnASlowConnection()
    {
        var active = 0;
        var peak = 0;
        var sync = new object();
        using var handler = new Handler(async request =>
        {
            var id = request.RequestUri!.Segments.Last();
            lock (sync) peak = Math.Max(peak, ++active);
            try
            {
                await Task.Delay(40);
                return Response(JsonSerializer.Serialize(new { entity_id = id, state = "on" }));
            }
            finally { lock (sync) active--; }
        });
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);
        var ids = Enumerable.Range(0, QuickActionPolicy.MaximumActions).Select(i => $"light.room_{i}").ToArray();
        var result = await client.GetQuickActionStatesAsync(ids, CancellationToken.None);
        Assert.Equal(ids.Length, result.Count);
        Assert.InRange(peak, 1, 4);
    }

    [Fact]
    public async Task ReadsLevelsAndExposesSlidersOnlyForCapableEntities()
    {
        const string payload = """
            [
              {"entity_id":"light.dimmer","state":"on","attributes":{"supported_color_modes":["rgb"],"brightness":179}},
              {"entity_id":"light.off","state":"off","attributes":{"supported_color_modes":["brightness"]}},
              {"entity_id":"light.basic","state":"off","attributes":{"supported_color_modes":["onoff"]}},
              {"entity_id":"light.away","state":"unavailable","attributes":{"supported_color_modes":["brightness"],"brightness":90}},
              {"entity_id":"media_player.speakers","state":"playing","attributes":{"supported_features":132,"volume_level":0.35}},
              {"entity_id":"media_player.fixed","state":"playing","attributes":{"supported_features":128,"volume_level":0.7}},
              {"entity_id":"media_player.invalid","state":"playing","attributes":{"supported_features":4,"volume_level":1.5}}
            ]
            """;
        using var data = JsonDocument.Parse(payload);
        using var handler = new Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(Response(path == "/api/states" ? payload :
                data.RootElement.EnumerateArray().Single(item =>
                    path == "/api/states/" + item.GetProperty("entity_id").GetString()).GetRawText()));
        });
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);

        var entities = (await client.GetQuickActionEntitiesAsync(CancellationToken.None))
            .ToDictionary(entity => entity.EntityId);
        Assert.Contains(QuickActionPolicy.Brightness, entities["light.dimmer"].Operations);
        Assert.Contains(QuickActionPolicy.Brightness, entities["light.off"].Operations);
        Assert.DoesNotContain(QuickActionPolicy.Brightness, entities["light.basic"].Operations);
        Assert.Equal([QuickActionPolicy.OpenMediaPlayer, QuickActionPolicy.Volume], entities["media_player.speakers"].Operations);
        Assert.Equal([QuickActionPolicy.OpenMediaPlayer], entities["media_player.fixed"].Operations);

        var states = await client.GetQuickActionStatesAsync(
            entities.Keys.ToArray(), CancellationToken.None);
        Assert.Equal(70, states["light.dimmer"].Brightness);
        Assert.Equal(0, states["light.off"].Brightness);
        Assert.Null(states["light.basic"].Brightness);
        Assert.Null(states["light.away"].Brightness);
        Assert.Equal(35, states["media_player.speakers"].Volume);
        Assert.Null(states["media_player.fixed"].Volume);
        Assert.Null(states["media_player.invalid"].Volume);
    }

    [Theory]
    [InlineData("closed", 1, false, QuickActionPolicy.OpenCover)]
    [InlineData("open", 3, false, QuickActionPolicy.CloseCover)]
    [InlineData("open", 3, true, null)]
    [InlineData("open", 1, false, null)]
    [InlineData("opening", 3, false, null)]
    [InlineData("closing", 3, false, null)]
    [InlineData("unavailable", 3, false, null)]
    [InlineData("unknown", 3, false, null)]
    public async Task CameraGateActionUsesTheReportedStateAndCapabilities(string state, int features,
        bool hasSeparateClose, string? expectedOperation)
    {
        const string gate = "cover.front_gate";
        using var handler = new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"/api/states/{gate}", request.RequestUri?.AbsolutePath);
            return Task.FromResult(Response($$"""
                {"entity_id":"{{gate}}","state":"{{state}}","attributes":{"device_class":"gate","supported_features":{{features}} } }
                """));
        });
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);
        var action = QuickActionPolicy.Create(gate, "Open gate", null, QuickActionPolicy.OpenCover,
            cameraEntityId: "camera.front_door");

        var reading = await client.GetCoverStateAsync(gate, CancellationToken.None);

        Assert.Equal(state, reading?.State);
        Assert.Equal(expectedOperation, QuickActionPolicy.ResolveCameraCoverOperation(action, reading, hasSeparateClose));
        Assert.Equal("open_cover", action.Operation);
    }

    [Fact]
    public void OneClickGateStillRequiresTheSameDirectionAndCapabilities()
    {
        var action = QuickActionPolicy.Create("cover.entry", "Open gate", "mdi:gate", QuickActionPolicy.OpenCover,
            cameraEntityId: "camera.entry", requireConfirmation: false);
        var gate = new QuickActionState("closed") { DeviceClass = "gate", SupportedFeatures = 3 };
        string? Resolve(QuickActionState state) => QuickActionPolicy.ResolveCameraCoverOperation(action, state, false);
        var selected = Resolve(gate);
        Assert.False(action.ShouldConfirm);
        Assert.Equal(QuickActionPolicy.OpenCover, selected);
        Assert.NotEqual(selected, Resolve(gate with { State = "open" }));
        Assert.Null(Resolve(gate with { State = "opening" }));
        Assert.Null(Resolve(gate with { SupportedFeatures = 2 }));
    }

    [Theory]
    [InlineData("cover.entry", "open_cover", null, true)]
    [InlineData("cover.entry", "open_cover", false, false)]
    [InlineData("cover.entry", "close_cover", true, true)]
    [InlineData("light.entry", "toggle", null, false)]
    [InlineData("light.entry", "toggle", true, true)]
    public void CameraConfirmationSurvivesTransfer(string id, string operation, bool? preference, bool expected)
    {
        var action = QuickActionPolicy.Create(id, "Entry", null, operation,
            cameraEntityId: "camera.entry", requireConfirmation: preference);
        var bytes = SettingsTransfer.Export(new Settings { QuickActions = [action] });
        var restored = Assert.Single(SettingsTransfer.Read(bytes).QuickActions);
        Assert.Equal(expected, restored.ShouldConfirm);
        Assert.Equal(action, restored);
        Assert.False(QuickActionPolicy.Create(id, "Entry", null, operation).ShouldConfirm);
    }

    [Fact]
    public async Task RejectsUnusableTileIdsBeforeStartingAnyRequests()
    {
        using var handler = new Handler(_ => throw new InvalidOperationException("Request must not be sent."));
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.GetQuickActionStatesAsync(["light.desk", "light.bad/thing"], CancellationToken.None));
    }

    [Fact]
    public async Task EmptyQuickActionStateRequestDoesNotContactServer()
    {
        using var handler = new Handler(_ => throw new InvalidOperationException("Request must not be sent."));
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);

        Assert.Empty(await client.GetQuickActionStatesAsync([], CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetQuickActionStatesAsync(
            Enumerable.Range(0, QuickActionPolicy.MaximumActions + 1).Select(i => $"light.room_{i}").ToArray(),
            CancellationToken.None));
    }

    [Fact]
    public async Task ListsOnlySupportedEntitiesAndUsesFriendlyNameAndIcon()
    {
        using var handler = new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/api/states", request.RequestUri?.AbsolutePath);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            return Task.FromResult(Response("""
                [
                  {"entity_id":"sensor.temperature","state":"19","attributes":{"friendly_name":"Temperature"}},
                  {"entity_id":"light.desk","state":"on","attributes":{"friendly_name":"Desk light","icon":"mdi:desk-lamp"}},
                  {"entity_id":"button.restart","state":"unknown","attributes":{"friendly_name":"Restart","icon":"invalid"}},
                  {"entity_id":"cover.blinds","state":"closed","attributes":{"friendly_name":"Office blinds","supported_features":11}},
                  {"entity_id":"light.\\bad","state":"off","attributes":{}}
                ]
                """));
        });
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);
        var entities = await client.GetQuickActionEntitiesAsync(CancellationToken.None);
        Assert.Equal(3, entities.Count);
        Assert.Equal(new QuickActionEntity("light.desk", "Desk light", "mdi:desk-lamp", "on"), entities[0]);
        Assert.Equal(new QuickActionEntity("cover.blinds", "Office blinds", "mdi:blinds", "closed", 11), entities[1]);
        Assert.Equal(new QuickActionEntity("button.restart", "Restart", "mdi:gesture-tap-button", "unknown"), entities[2]);
    }

    [Fact]
    public async Task UsesCoverDeviceClassForAutomaticIconWithoutReplacingExplicitIcon()
    {
        using var handler = new Handler(_ => Task.FromResult(Response("""
            [
              {"entity_id":"cover.gate","state":"closed","attributes":{"device_class":"gate","supported_features":3}},
              {"entity_id":"cover.garage","state":"closed","attributes":{"device_class":"garage","supported_features":3}},
              {"entity_id":"cover.door","state":"closed","attributes":{"device_class":"door","supported_features":3}},
              {"entity_id":"cover.custom","state":"closed","attributes":{"device_class":"gate","icon":"mdi:star","supported_features":3}},
              {"entity_id":"cover.invalid","state":"closed","attributes":{"device_class":"gate","icon":"invalid","supported_features":3}}
            ]
            """)));
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);

        var entities = await client.GetQuickActionEntitiesAsync(CancellationToken.None);

        Assert.Equal("mdi:gate", entities.Single(entity => entity.EntityId == "cover.gate").Icon);
        Assert.Equal("mdi:garage", entities.Single(entity => entity.EntityId == "cover.garage").Icon);
        Assert.Equal("mdi:door", entities.Single(entity => entity.EntityId == "cover.door").Icon);
        Assert.Equal("mdi:star", entities.Single(entity => entity.EntityId == "cover.custom").Icon);
        Assert.Equal("mdi:gate", entities.Single(entity => entity.EntityId == "cover.invalid").Icon);
    }

    [Theory]
    [InlineData("light.desk", "toggle", "/api/services/light/toggle")]
    [InlineData("switch.socket", "turn_off", "/api/services/switch/turn_off")]
    [InlineData("script.good_night", "run", "/api/services/script/turn_on")]
    [InlineData("scene.evening", "run", "/api/services/scene/turn_on")]
    [InlineData("button.restart", "run", "/api/services/button/press")]
    [InlineData("cover.blinds", "toggle", "/api/services/cover/toggle")]
    [InlineData("cover.blinds", "open_cover", "/api/services/cover/open_cover")]
    [InlineData("cover.blinds", "close_cover", "/api/services/cover/close_cover")]
    [InlineData("cover.blinds", "stop_cover", "/api/services/cover/stop_cover")]
    public async Task InvokesOnlyTheSelectedEntity(string entityId, string operation, string path)
    {
        using var handler = new Handler(async request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(path, request.RequestUri?.AbsolutePath);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.Equal(entityId, body.RootElement.GetProperty("entity_id").GetString());
            Assert.Single(body.RootElement.EnumerateObject());
            return Response("[]");
        });
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);
        await client.InvokeQuickActionAsync(QuickActionPolicy.Create(entityId, "Action", "", operation), CancellationToken.None);
    }

    [Fact]
    public async Task InvalidActionNeverReachesTheServer()
    {
        using var handler = new Handler(_ => throw new InvalidOperationException("Request must not be sent."));
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);
        await Assert.ThrowsAsync<ArgumentException>(() => client.InvokeQuickActionAsync(
            new("sensor.temperature", "Temperature", "mdi:thermometer", "toggle"), CancellationToken.None));
    }

    [Theory]
    [InlineData("light.desk", "brightness", 70, "light/turn_on", "brightness_pct", 70)]
    [InlineData("light.desk", "brightness", 0, "light/turn_off", null, 0)]
    [InlineData("media_player.speakers", "volume", 35, "media_player/volume_set", "volume_level", 0.35)]
    [InlineData("media_player.speakers", "volume", 0, "media_player/volume_set", "volume_level", 0)]
    public async Task SendsOnlyTheSelectedEntityAndLevel(string entityId, string operation, int percent,
        string service, string? property, double value)
    {
        using var handler = new Handler(async request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/services/" + service, request.RequestUri?.AbsolutePath);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Assert.Equal(entityId, body.RootElement.GetProperty("entity_id").GetString());
            if (property is null) Assert.Single(body.RootElement.EnumerateObject());
            else
            {
                Assert.Equal(2, body.RootElement.EnumerateObject().Count());
                Assert.Equal(value, body.RootElement.GetProperty(property).GetDouble());
            }
            return Response("[]");
        });
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);
        await client.InvokeQuickActionAsync(QuickActionPolicy.Create(entityId, "Level", "", operation),
            CancellationToken.None, percent);
    }

    [Theory]
    [InlineData("brightness", null)]
    [InlineData("brightness", 101)]
    [InlineData("brightness", -1)]
    [InlineData("toggle", 50)]
    public async Task RejectsMissingOutOfRangeOrUnexpectedLevelBeforeMakingRequest(string operation, int? percentage)
    {
        using var handler = new Handler(_ => throw new InvalidOperationException("Request must not be sent."));
        using var client = new HaClient(new Uri("https://ha.example/"), "test-only", handler);
        var action = QuickActionPolicy.Create("light.desk", "Level", "", operation);
        await Assert.ThrowsAsync<ArgumentException>(
            () => client.InvokeQuickActionAsync(action, CancellationToken.None, percentage));
    }

    private static HttpResponseMessage Response(string json) => new(HttpStatusCode.OK)
    { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => respond(request);
    }
}
