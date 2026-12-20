// Compiled only for the disposable Windows UI test build.
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using HassConnect.App.Services;
using HassConnect.App.Views;
using HassConnect.Core;
using HassConnect.HomeAssistant;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace HassConnect.App;

public sealed partial class MainWindow
{
    partial void InitializeSmokeChecks()
    {
        if (!UserDataDirectory.IsIsolated || _session is not { IsRegistered: false } session)
            throw new InvalidOperationException("Use an empty test profile.");
        Root.Loaded += async (_, _) =>
        {
            var log = new StringBuilder();
            try
            {
                using var home = new TestHome();
                await session.ConnectAsync(home.Address, "UI fixture", "test-only");
                await home.ConfigStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var watch = Stopwatch.StartNew();
                var save = session.SetEnabledAsync("cpu_usage", true);
                await Task.WhenAny(save, Task.Delay(750));
                var savedDuringReport = save.IsCompletedSuccessfully;
                home.ReleaseConfig.TrySetResult();
                await save;
                log.AppendLine($"Saved sensor choice in {watch.ElapsedMilliseconds} ms, before response: {savedDuringReport}");
                await WaitUntilAsync(() => session.LastReported is not null);
                Check(session.Settings.EnabledSensors.Contains("cpu_usage"), "A late report reverted the local choice.");

                var loader = new MediaArtworkLoader(session);
                var album = Enumerable.Range(0, 100).Select(i =>
                    loader.LoadAsync($"/art/{i / 5}", 96, CancellationToken.None)).ToArray();
                var images = await Task.WhenAll(album);
                Check(images.All(image => image is not null), "Missing album art.");
                log.AppendLine($"100 rows, 20 covers, {home.Downloads} HTTP requests");
                Check(savedDuringReport, "Reporting delayed settings.");
                Check(home.Downloads == 20, "Duplicate downloads.");

                using var row = new CancellationTokenSource();
                var first = loader.LoadAsync("/art/shared", 96, row.Token);
                var second = loader.LoadAsync("/art/shared", 96, CancellationToken.None);
                row.Cancel();
                try { await first; throw new InvalidOperationException("Recycled row was retained."); }
                catch (OperationCanceledException) when (row.IsCancellationRequested) { }
                Check(await second is not null && home.Downloads == 21, "A recycled row broke a shared load.");

                await new MediaPlayerWindow(session, ElementTheme.Default).CheckPlayerControlsAsync(home, log);
                log.AppendLine("Radio, track and live volume checks passed in the full and mini player");
                _quickAccessWindow!.CheckPlayerTiles();
                foreach (var choice in QuickActionIcons.Choices)
                {
                    QuickActionPolicy.Create("switch.test", "Test", choice.Id, QuickActionPolicy.Toggle);
                    _ = choice.CreateSource(20);
                }
                log.AppendLine($"Quick access player states and {QuickActionIcons.Choices.Count} icons passed");

                var camera = QuickActionPolicy.Create("camera.entry", "Entry", null, QuickActionPolicy.ViewCamera);
                await session.SaveQuickActionAsync(camera, null);
                await session.SaveQuickActionAsync(QuickActionPolicy.Create("cover.entry", "Open gate", "mdi:gate",
                    QuickActionPolicy.OpenCover, cameraEntityId: camera.EntityId, requireConfirmation: false), null);
                await new CameraPreviewWindow(session, ElementTheme.Default).CheckCameraAsync(home);
                log.AppendLine("Gate clicks, direction recheck and manual view passed");
                await CheckEditorAsync(session, home, camera);
                log.AppendLine("Switching entities, cancelling search and offline save passed");

                home.HoldNextConfig();
                await session.SetEnabledAsync("cpu_usage", false);
                await home.ConfigStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                await session.ResetConnectionAsync().WaitAsync(TimeSpan.FromSeconds(2));
                home.ReleaseConfig.TrySetResult();
                await Task.Delay(200);
                Check(session.State == SessionState.Disconnected && session.LastReported is null,
                    "A report from the old connection changed the reset session.");
                log.AppendLine("All fixture checks passed");
            }
            catch (Exception ex) { log.AppendLine(ex.ToString()); }
            finally
            {
                File.WriteAllText(Path.Combine(UserDataDirectory.Path, "checks.txt"), log.ToString());
                await QuitAsync();
            }
        };
    }

    private async Task CheckEditorAsync(SensorSession session, TestHome home, QuickActionDefinition camera)
    {
        var editor = new QuickActionEditor(session) { XamlRoot = Root.XamlRoot };
        var editing = editor.EditAsync(1, camera);
        var entities = (ListView)editor.FindName("QuickEntityList");
        await WaitUntilAsync(() => entities.SelectedItem is QuickEntityChoice);
        var confirm = (SettingsRow)editor.FindName("RequireConfirmationRow");
        Check(!confirm.IsOn, "Editor lost the saved gate setting.");
        var search = (TextBox)editor.FindName("QuickEntitySearch");
        search.Text = "blinds";
        await WaitUntilAsync(() => entities.Items.Count == 1 && ((QuickEntityChoice)entities.Items[0]).EntityId == "cover.blinds");
        entities.SelectedIndex = 0;
        Check(confirm.IsOn, "New cover inherited one click from the previous entity.");
        search.Text = "cancel this search";
        editor.Hide();
        await editing;
        await Task.Delay(250);
        Check(session.Settings.QuickActions[1].EntityId == "cover.entry", "Cancel committed the new selection.");

        home.DiscoveryOffline = true;
        editor = new QuickActionEditor(session) { XamlRoot = Root.XamlRoot };
        editing = editor.EditAsync(1, camera);
        var status = (TextBlock)editor.FindName("QuickEntityStatus");
        await WaitUntilAsync(() => status.Text.Contains("unavailable", StringComparison.OrdinalIgnoreCase));
        ((TextBox)editor.FindName("QuickActionLabelBox")).Text = "Open entry";
        Click((Button)editor.FindName("SaveQuickActionButton"));
        await editing.WaitAsync(TimeSpan.FromSeconds(5));
        Check(session.Settings.QuickActions[1] is { Label: "Open entry", ShouldConfirm: false },
            "Offline save lost the action or its confirmation choice.");
    }

    internal static void Click(Button button) =>
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();

    internal static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static async Task WaitUntilAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (!ready()) await Task.Delay(25, timeout.Token);
    }
}

internal sealed partial class QuickAccessWindow
{
    internal void CheckPlayerTiles()
    {
        var wide = QuickActionPolicy.Create("media_player.wide", "Lounge", "mdi:speaker",
            QuickActionPolicy.OpenMediaPlayer, QuickActionSize.Wide);
        var compact = wide with { EntityId = "media_player.small", Size = QuickActionSize.Compact };
        PopulateActions([wide, compact], isConnected: true);
        var player = new MediaPlayerState(wide.EntityId, wide.Label, "playing", MediaPlayerFeatures.VolumeSet)
        {
            Title = "Track", Artist = "Artist", Volume = 0.42
        };
        var button = _tiles[0].Input;
        var subtitle = _tiles[0].Status!;
        // Exercise the normal update path without activating a tray popup.
        IsVisible = true;
        try
        {
            SetMediaPlayerState(wide.EntityId, player);
            MainWindow.Check(subtitle.Text == "Track by Artist" &&
                AutomationProperties.GetName(button).Contains("Playing. Track by Artist. Volume 42%."),
                "Wide tile lost its track or accessible playback details.");
            SetMediaPlayerState(wide.EntityId, player with { Volume = 0 });
            MainWindow.Check(subtitle.Text == "Track by Artist" &&
                ToolTipService.GetToolTip(button) is string tooltip && tooltip.Contains("Volume 0%."),
                "Volume updates should refresh only the description.");
            SetMediaPlayerState(wide.EntityId, player with { State = "paused", IsMuted = true });
            MainWindow.Check(subtitle.Text == "Paused" && AutomationProperties.GetName(button).Contains("Muted."),
                "Paused tile lost its state or mute information.");
            SetMediaPlayerState(wide.EntityId, player with { Artist = " track ", Volume = null });
            MainWindow.Check(subtitle.Text == "Track" && !AutomationProperties.GetName(button).Contains("Volume"),
                "Repeated artist or absent volume left extra text.");
            SetMediaPlayerState(wide.EntityId, player with { Title = null, Channel = "Station" });
            MainWindow.Check(subtitle.Text == "Station", "Station fallback included a stray artist.");
            SetMediaPlayerState(wide.EntityId, player with { State = "off" });
            MainWindow.Check(subtitle.Text == "Off" && !AutomationProperties.GetName(button).Contains("Track"),
                "Powered down player kept stale details.");

            SetMediaPlayerState(compact.EntityId, player with { EntityId = compact.EntityId });
            MainWindow.Check(_tiles[1].Status!.Text == "Track" &&
                AutomationProperties.GetName(_tiles[1].Input).Contains("Track by Artist. Volume 42%."),
                "Compact tile did not keep the full accessible description.");
        }
        finally { Hide(); }
    }
}

public sealed partial class MediaPlayerWindow
{
    internal async Task CheckPlayerControlsAsync(TestHome home, StringBuilder log)
    {
        var station = new MediaPlayerState("media_player.test", "Speaker", "playing",
            MediaPlayerFeatures.PreviousTrack | MediaPlayerFeatures.NextTrack | MediaPlayerFeatures.ShuffleSet |
            MediaPlayerFeatures.RepeatSet | MediaPlayerFeatures.Pause | MediaPlayerFeatures.Stop |
            MediaPlayerFeatures.VolumeSet | MediaPlayerFeatures.Seek)
        {
            ContentId = "library://radio/42", ContentType = "music", Position = 0, Volume = 0.5
        };
        Control[] queue = [PreviousButton, NextButton, ShuffleButton, RepeatButton];
        try
        {
            CheckControls();
            _miniMode = true;
            ApplyModeLayout();
            CheckControls();
            _entityId = station.EntityId;
            _playerLifetime = new();
            _volumeInput.BeginPointer();
            VolumeSlider.Value = 49;
            VolumeSlider.Value = 48;
            await MainWindow.WaitUntilAsync(() => home.VolumeLevels.Count == 1);
            MainWindow.Check(home.VolumeLevels[0] == 0.48, "The drag sent an obsolete volume.");

            // The first write is still in flight. Keep showing local input and skip any backlog.
            VolumeSlider.Value = 47;
            VolumeSlider.Value = 46;
            await Task.Delay(120);
            _volumeInput.Update(100, 50, enabled: true);
            MainWindow.Check(VolumeValue.Text == "46%" && home.VolumeLevels.Count == 1,
                "A poll interrupted the drag or volume writes overlapped.");
            VolumeSlider.Value = 45;
            _volumeInput.FinishPointer();
            home.ReleaseVolume.TrySetResult();
            await MainWindow.WaitUntilAsync(() => home.VolumeLevels.Count >= 2 && _commandGate.CurrentCount == 1);
            _volumeInput.Update(100, 48, enabled: true);
            MainWindow.Check(VolumeSlider.Value == 45, "A stale poll moved the volume back after release.");

            _seekInput.BeginPointer();
            SeekSlider.Value = 25;
            await Task.Delay(550);
            _seekInput.Reset();
            _volumeInput.Update(100, 42, enabled: true);
            MainWindow.Check(VolumeSlider.Value == 42 && home.VolumeLevels.SequenceEqual([0.48, 0.45]) &&
                home.OtherPlayerRequests == 0, "The player lost the final level or sent extra requests.");

            _miniMode = false;
            ApplyModeLayout();
            home.VolumeLevels.Clear();
            var watch = Stopwatch.StartNew();
            _volumeInput.BeginPointer();
            for (var level = 41; level >= 12; level--)
            {
                VolumeSlider.Value = level;
                await Task.Delay(16);
            }
            var duringDrag = home.VolumeLevels.Count;
            _volumeInput.FinishPointer();
            await MainWindow.WaitUntilAsync(() => home.VolumeLevels.LastOrDefault() == 0.12);
            log.AppendLine($"30 volume changes in {watch.ElapsedMilliseconds} ms, {duringDrag} writes during the drag, " +
                $"{home.VolumeLevels.Count} total");
            MainWindow.Check(duringDrag >= 2 && home.VolumeLevels.Count < 30 &&
                home.VolumeLevels.SequenceEqual(home.VolumeLevels.Distinct().OrderDescending()),
                "The slider stalled, flooded the player or replayed an older level.");
        }
        finally
        {
            home.ReleaseVolume.TrySetResult();
            Close();
        }

        void CheckControls()
        {
            RenderState(station, "");
            MainWindow.Check(queue.All(button => !button.IsEnabled) && !SeekSlider.IsEnabled,
                "A single radio station enabled track controls.");
            MainWindow.Check(PlayButton.IsEnabled && StopButton.IsEnabled && VolumeSlider.IsEnabled,
                "Radio lost pause, stop or volume.");
            RenderState(station with { ContentId = "library://track/42", Duration = 200 }, "");
            MainWindow.Check(queue.All(button => button.IsEnabled) && SeekSlider.IsEnabled,
                "Switching from radio to a track left controls disabled.");
        }
    }
}

public sealed partial class CameraPreviewWindow
{
    internal async Task CheckCameraAsync(TestHome home)
    {
        // Supply a live surface without starting WebRTC or opening any audio device.
        _request = new("camera.entry", "Simulated entry");
        _attempt = new();
        _soundEnabled = false;
        var closed = false;
        Closed += (_, _) => closed = true;
        try
        {
            OpenCamera(_request);
            SetStatus("Live", live: true);
            await MainWindow.WaitUntilAsync(() => _cameraActionControls.Count == 1 && _cameraActionControls[0].Control.IsEnabled);
            var button = (Button)_cameraActionControls[0].Control;
            var label = _cameraActionControls[0].Label!;
            MainWindow.Check(label.Text == "Open gate" && AutomationProperties.GetName(button) == "Open gate, Closed",
                "The gate shortcut should show the command and keep the state accessible.");
            MainWindow.Click(button);
            if (button.IsEnabled) MainWindow.Click(button);
            await MainWindow.WaitUntilAsync(() => home.Writes == 1 && !_cameraActionBusy);
            MainWindow.Check(home.LastOperation == "open_cover" && !CameraActionFeedback.IsOpen, "Unexpected action or banner.");
            await MainWindow.WaitUntilAsync(() => button.IsEnabled);
            MainWindow.Check(home.Writes == 1, "Double click sent two commands.");
            home.GateState = "open";
            MainWindow.Click(button);
            await MainWindow.WaitUntilAsync(() => CameraActionFeedback.IsOpen);
            MainWindow.Check(home.Writes == 1 && _coverStates["cover.entry"]?.State == "open", "Stale direction sent a command.");
            MainWindow.Check(label.Text == "Close gate" && AutomationProperties.GetName(button) == "Close gate, Open",
                "The gate shortcut did not switch direction.");
            home.GateState = "closing";
            await MainWindow.WaitUntilAsync(() => label.Text == "Closing" && !button.IsEnabled);
            var alert = new CameraOpenRequest("camera.entry", Automatic: true, StartMuted: true,
                AutoCloseAfter: TimeSpan.FromMilliseconds(150));
            OpenCamera(alert);
            OpenCamera(alert);
            await Task.Delay(350);
            MainWindow.Check(!closed && !_autoClose.IsRunning && _request?.Automatic == false, "Alert replaced the manual view.");
        }
        finally { if (!closed) Close(); }
    }
}

internal sealed class TestHome : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly byte[] _art = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "hass-connect.png"));
    private bool _enabled;
    public string Address { get; }
    public int Downloads { get; private set; }
    public List<double> VolumeLevels { get; } = [];
    public TaskCompletionSource ReleaseVolume { get; } = new();
    public int OtherPlayerRequests { get; private set; }
    public TaskCompletionSource ConfigStarted { get; private set; } = new();
    public TaskCompletionSource ReleaseConfig { get; private set; } = new();
    public string GateState { get; set; } = "closed";
    public int Writes { get; private set; }
    public string? LastOperation { get; private set; }
    public bool DiscoveryOffline { get; set; }

    public void HoldNextConfig()
    {
        ConfigStarted = new();
        ReleaseConfig = new();
    }

    public TestHome()
    {
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        Address = $"http://127.0.0.1:{((IPEndPoint)socket.LocalEndpoint).Port}/";
        socket.Stop();
        _listener.Prefixes.Add(Address);
        _listener.Start();
        _ = ListenAsync();
    }

    private async Task ListenAsync()
    {
        try
        {
            while (_listener.IsListening)
                _ = RespondAsync(await _listener.GetContextAsync());
        }
        catch (Exception) when (!_listener.IsListening) { }
    }

    private async Task RespondAsync(HttpListenerContext context)
    {
        using var response = context.Response;
        try
        {
            var path = context.Request.Url!.AbsolutePath;
            if (path.StartsWith("/art/", StringComparison.Ordinal))
            {
                Downloads++;
                await Task.Delay(35);
                response.ContentType = "image/png";
                await response.OutputStream.WriteAsync(_art);
                return;
            }
            var body = await new StreamReader(context.Request.InputStream).ReadToEndAsync();
            if (path == "/api/services/media_player/volume_set")
            {
                using var command = JsonDocument.Parse(body);
                VolumeLevels.Add(command.RootElement.GetProperty("volume_level").GetDouble());
                await ReleaseVolume.Task;
                return;
            }
            if (path.StartsWith("/api/services/media_player/", StringComparison.Ordinal) ||
                path == "/api/states/media_player.test")
            {
                OtherPlayerRequests++;
                response.StatusCode = 404;
                return;
            }
            if (path == "/api/states" && DiscoveryOffline) { response.StatusCode = 503; return; }
            if (path.StartsWith("/api/services/cover/", StringComparison.Ordinal))
            {
                Writes++;
                LastOperation = path.Split('/')[^1];
                await Task.Delay(100);
                return;
            }
            object Cover(string id) => new { entity_id = id, state = GateState,
                attributes = new { supported_features = 3, device_class = "gate" } };
            object result = path switch
            {
                "/api/config" => new { components = new[] { "mobile_app" } },
                "/api/mobile_app/registrations" => new { webhook_id = "fixture" },
                "/api/webhook/fixture" => await WebhookAsync(body),
                "/api/states/cover.entry" => Cover("cover.entry"),
                "/api/states" => new[] { Cover("cover.entry"), Cover("cover.blinds") },
                _ => throw new InvalidDataException(path)
            };
            response.ContentType = "application/json";
            await response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(result));
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { }
    }

    private async Task<object> WebhookAsync(string body)
    {
        using var message = JsonDocument.Parse(body);
        var root = message.RootElement;
        switch (root.GetProperty("type").GetString())
        {
            case "get_config":
                var disabled = !_enabled;
                ConfigStarted.TrySetResult();
                await ReleaseConfig.Task;
                return new { entities = new { cpu_usage = new { disabled } } };
            case "register_sensor":
                _enabled = !root.GetProperty("data").GetProperty("disabled").GetBoolean();
                break;
            case "update_sensor_states":
                return new { cpu_usage = new { success = true } };
        }
        return new { };
    }

    public void Dispose() => _listener.Close();
}
