using System.Net;
using HassConnect.App.Services;
using HassConnect.HomeAssistant;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.UI.ViewManagement;

namespace HassConnect.App;

public sealed partial class MediaPlayerWindow : Window
{
    private readonly SensorSession _session;
    private readonly MediaArtworkLoader _artworkLoader;
    private readonly DispatcherQueueTimer _timelineTimer;
    private readonly MediaLevelInput _seekInput;
    private readonly MediaLevelInput _volumeInput;
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly UISettings _uiSettings = new();
    private CancellationTokenSource? _playerLifetime;
    private CancellationTokenSource? _artworkLoad;
    private MediaPlayerState? _state;
    private string? _entityId;
    private (string? Local, string? Direct) _artworkPaths;
    private DateTimeOffset _artworkRetryAt;
    private string _label = "";
    private bool _closed;
    private bool _readFailed;
    private bool _playbackBarsAnimating;
    private long _stateRequestVersion;
    private long _stateAppliedVersion;

    internal MediaPlayerWindow(SensorSession session, ElementTheme theme)
    {
        InitializeComponent();
        ConfigureTitleBar();
        _session = session;
        _artworkLoader = new(session);
        _seekInput = new(SeekSlider, DispatcherQueue, value => InvokeAsync(new(MediaPlayerAction.Seek, value)),
            value => ElapsedText.Text = FormatTime(value));
        _volumeInput = new(VolumeSlider, DispatcherQueue, value => InvokeAsync(new(MediaPlayerAction.SetVolume, value / 100)),
            value => VolumeValue.Text = $"{value:F0}%", live: true);
        _timelineTimer = DispatcherQueue.CreateTimer();
        _timelineTimer.Interval = TimeSpan.FromSeconds(1);
        _timelineTimer.Tick += (_, _) => UpdateTimeline();

        SetTheme(theme);
        WindowRoot.ActualThemeChanged += (_, _) => WindowTitleBar.Apply(this, WindowRoot.ActualTheme);
        Surface.Loaded += Surface_Loaded;
        Activated += (_, args) =>
        {
            if (_miniResizePending && args.WindowActivationState != WindowActivationState.Deactivated)
                ResizeMiniForPowerState();
        };
        AppWindow.Changed += (_, args) => { if (args.DidPositionChange) UpdateWindowLimits(); };
        PopupTaskbarIcon.Apply(this, "media-player", "HassConnect.MediaPlayer");
        Closed += (_, _) =>
        {
            _closed = true;
            StopPlayer();
            ResetLibrary(null);
        };
    }

    internal void SetTheme(ElementTheme theme)
    {
        WindowRoot.RequestedTheme = theme;
        WindowTitleBar.Apply(this, WindowRoot.ActualTheme);
    }

    internal void OpenPlayer(string entityId, string label)
    {
        if (_entityId != entityId)
        {
            StopPlayer();
            _entityId = entityId;
            _label = string.IsNullOrWhiteSpace(label) ? entityId : label;
            ResetLibrary(entityId);
            RenderState(null, "Connecting…");
            _playerLifetime = new();
            _timelineTimer.Start();
            _ = PollPlayerAsync(entityId, _playerLifetime.Token);
        }

        Activate();
        WindowActivation.RestoreAndActivate(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    private void Surface_Loaded(object sender, RoutedEventArgs args)
    {
        Surface.Loaded -= Surface_Loaded;
        WindowTitleBar.Apply(this, WindowRoot.ActualTheme);
        UpdateWindowLimits();
        if (Surface.XamlRoot is not { } root) return;
        root.Changed += XamlRoot_Changed;
        Closed += (_, _) => root.Changed -= XamlRoot_Changed;
    }

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateWindowLimits();

    private void Close_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (_miniMode || _library?.TryClearSearch() != true && _library?.TryGoBack() != true) Close();
    }

    private void Filter_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) =>
        args.Handled = !_miniMode && _library?.TryFocusSearch() == true;

    private async Task PollPlayerAsync(string entityId, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var connected = await RefreshPlayerAsync(entityId, token);
                await Task.Delay(TimeSpan.FromSeconds(connected ? 3 : 6), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task<bool> RefreshPlayerAsync(string entityId, CancellationToken token)
    {
        var requestVersion = ++_stateRequestVersion;
        MediaPlayerState? state;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            state = await _session.GetPlaybackStateAsync(entityId, _state, deadline.Token);
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested || requestVersion < _stateAppliedVersion) return false;
            _stateAppliedVersion = requestVersion;
            if (!_readFailed) AppLog.Write("Read media player", ex);
            _readFailed = true;
            if (_pendingPowerAction is null)
                RenderState(null, ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
                    ? "Sign-in required" : "Can’t reach Home Assistant");
            return false;
        }

        if (token.IsCancellationRequested || requestVersion < _stateAppliedVersion) return true;
        _stateAppliedVersion = requestVersion;
        _readFailed = false;
        RenderState(state, "Player unavailable");
        return true;
    }

    private void RenderState(MediaPlayerState? state, string missingStatus)
    {
        var available = IsAvailable(state);
        var hasMedia = available && !IsPoweredDown(state);
        if (_state?.ContentId != state?.ContentId || _state?.Title != state?.Title)
            _seekInput.Reset();
        _state = state;

        var name = state is { } && state.Name != state.EntityId ? state.Name : _label;
        SetText(PlayerName, name);
        ToolTipService.SetToolTip(PlayerName, name);
        if (_miniMode) SetText(PlayerCaption, name);
        SetText(PlaybackStatus, state?.State switch
        {
            "playing" => "Playing",
            "paused" => "Paused",
            "buffering" => "Buffering…",
            "on" => "On",
            "idle" => "Idle",
            _ => missingStatus
        });
        var title = hasMedia ? state!.DisplayTitle : null;
        SetText(TrackTitle, title ?? (hasMedia ? "Nothing playing" : ""));
        TrackTitle.Visibility = Show(hasMedia);
        ToolTipService.SetToolTip(TrackTitle, title);
        string?[] metadata = hasMedia ? [state!.Artist, state.Album, state.SeriesTitle, state.Source] : [];
        var details = metadata.Where(text => !string.IsNullOrWhiteSpace(text))
            .Distinct(StringComparer.Ordinal).Take(2).ToArray();
        var trackDetails = details.ElementAtOrDefault(0);
        SetText(TrackDetails, trackDetails ?? "");
        ToolTipService.SetToolTip(TrackDetails, trackDetails);
        SetText(TrackContext, details.ElementAtOrDefault(1) ?? "");
        UpdateTrackContextVisibility();
        SetArtwork(hasMedia ? state!.LocalArtwork : null, hasMedia ? state!.Artwork : null);

        RenderPlayerControls();
        _library?.SetCapabilities(state is null ? null : state.Supports(MediaPlayerFeatures.BrowseMedia) && available,
            available && state!.Supports(MediaPlayerFeatures.PlayMedia),
            available && state!.Supports(MediaPlayerFeatures.SearchMedia), state is null ? null : state.DeviceClass == "speaker");
    }

    private void UpdatePlaybackBars(bool playing)
    {
        PlaybackBars.Visibility = Show(playing);
        var animate = playing && _uiSettings.AnimationsEnabled &&
            AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        if (animate == _playbackBarsAnimating) return;
        _playbackBarsAnimating = animate;
        if (animate) PlaybackBarsMotion.Begin();
        else PlaybackBarsMotion.Stop();
    }

    private void UpdateTimeline()
    {
        var state = _state;
        if (state is not { State: "playing" or "paused" or "buffering" or "on" or "idle", Duration: > 0, Position: >= 0 })
        {
            _seekInput.Update(1, 0, enabled: false);
            SeekSlider.Visibility = Visibility.Visible;
            PlaybackProgress.Visibility = Visibility.Collapsed;
            SetText(ElapsedText, "–:––");
            SetText(DurationText, "–:––");
            return;
        }

        var duration = state.Duration.Value;
        var elapsed = state.Position.Value;
        if (state.State == "playing" && state.PositionUpdatedAt is { } updated)
            elapsed += Math.Max(0, (DateTimeOffset.UtcNow - updated).TotalSeconds);
        elapsed = Math.Clamp(elapsed, 0, duration);
        var canSeek = state.State != "idle" && state.Supports(MediaPlayerFeatures.Seek);
        SeekSlider.Visibility = Show(canSeek);
        PlaybackProgress.Visibility = Show(!canSeek);
        _seekInput.Update(duration, elapsed, canSeek && _pendingPowerAction is null);
        PlaybackProgress.Maximum = duration;
        PlaybackProgress.Value = elapsed;
        SetText(DurationText, FormatTime(duration));
    }

    private void SetArtwork(string? local, string? direct)
    {
        var paths = (Local: local, Direct: direct);
        if (_artworkPaths == paths)
        {
            if (Artwork.Source is not null || _artworkLoad is not null || DateTimeOffset.UtcNow < _artworkRetryAt) return;
        }
        else
        {
            _artworkPaths = paths;
            _artworkLoad?.Cancel();
            _artworkLoad = null;
            Artwork.Source = null;
            ArtworkFallback.Visibility = Visibility.Visible;
        }
        if ((local is not null || direct is not null) && _playerLifetime is { } player)
            _ = LoadArtworkAsync(paths, player.Token);
    }

    private async Task LoadArtworkAsync((string? Local, string? Direct) paths, CancellationToken lifetime)
    {
        using var load = _artworkLoad = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        var token = load.Token;
        Exception? failure = null;
        try
        {
            foreach (var artwork in new[] { paths.Local, paths.Direct }.Distinct(StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(artwork)) continue;
                try
                {
                    if (await _artworkLoader.LoadAsync(artwork, 400, token) is not { } image) continue;
                    token.ThrowIfCancellationRequested();
                    Artwork.Source = image;
                    ArtworkFallback.Visibility = Visibility.Collapsed;
                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex) { failure = ex; }
            }
            if (failure is not null) AppLog.Write("Media player artwork", failure);
            _artworkRetryAt = DateTimeOffset.UtcNow.AddSeconds(30);
        }
        finally { if (ReferenceEquals(_artworkLoad, load)) _artworkLoad = null; }
    }

    private void StopPlayer()
    {
        _timelineTimer.Stop();
        UpdatePlaybackBars(false);
        _optionsFlyout?.Hide();
        _seekInput.Reset();
        _volumeInput.Reset();
        SetArtwork(null, null);
        _playerLifetime?.Cancel();
        _playerLifetime?.Dispose();
        _playerLifetime = null;
        _entityId = null;
        _state = null;
        _pendingPowerAction = null;
        _unconfirmedPowerAction = null;
        _readFailed = false;
        if (!_closed) Feedback.IsOpen = false;
    }

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Floor(seconds));
        return time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private static void SetOptionalText(TextBlock block, string? text)
    {
        SetText(block, text ?? "");
        block.Visibility = Show(text is not null);
        ToolTipService.SetToolTip(block, text);
    }

    private static void SetText(TextBlock block, string text)
    {
        if (block.Text != text) block.Text = text;
    }
}
