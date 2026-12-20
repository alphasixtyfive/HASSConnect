using System.Net;
using HassConnect.App.Services;
using HassConnect.HomeAssistant;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace HassConnect.App;

public sealed partial class MediaPlayerWindow
{
    private static readonly TimeSpan PowerCommandTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PowerCheckInterval = TimeSpan.FromSeconds(1);

    private MenuFlyout? _optionsFlyout;
    private MediaPlayerAction? _pendingPowerAction;
    private MediaPlayerAction? _unconfirmedPowerAction;
    private bool _showPowerState;

    private static bool IsPoweredDown(MediaPlayerState? state) => state?.State is "off" or "standby";

    private static bool IsAvailable(MediaPlayerState? state) => state is { State: not ("unknown" or "unavailable") };

    private static bool IsPowerConfirmed(MediaPlayerState? state, MediaPlayerAction action) =>
        IsAvailable(state) && IsPoweredDown(state) == (action == MediaPlayerAction.TurnOff);

    private void RenderPlayerControls()
    {
        UpdateControls(IsAvailable(_state) ? _state : null);
        RenderPowerState();
        if (_library is not null) _library.IsEnabled = _pendingPowerAction is null;
        UpdateTimeline();
    }

    private void RenderPowerState()
    {
        if (_unconfirmedPowerAction is { } unconfirmed && IsPowerConfirmed(_state, unconfirmed))
            _unconfirmedPowerAction = null;

        var pending = _pendingPowerAction is { } action && !IsPowerConfirmed(_state, action);
        var turningOff = pending && _pendingPowerAction == MediaPlayerAction.TurnOff;
        var turningOn = pending && _pendingPowerAction == MediaPlayerAction.TurnOn;
        var off = IsPoweredDown(_state);
        var showPowerState = off || turningOn;
        PowerStatePanel.Visibility = Show(showPowerState);
        NowPlayingMetadata.Visibility = Timeline.Visibility = TransportLayout.Visibility = Show(!showPowerState);
        DeviceControls.Visibility = Show(!showPowerState);
        TurnOnButton.Visibility = Show(off && !turningOn && _state?.Supports(MediaPlayerFeatures.TurnOn) == true);
        TurnOnButton.IsEnabled = _pendingPowerAction is null;
        SetText(PowerStateText, turningOn ? "Turning on…" : _state?.State == "standby" ? "Player on standby" : "Player off");
        SetOptionalText(PowerStateDetail, _unconfirmedPowerAction == MediaPlayerAction.TurnOn
            ? "Power on unconfirmed" : null);

        var powerStatus = turningOff ? "Turning off…" : _unconfirmedPowerAction switch
        {
            MediaPlayerAction.TurnOff => "Power off unconfirmed",
            MediaPlayerAction.TurnOn => "Power on unconfirmed",
            _ => null
        };
        SetText(PowerOperationText, powerStatus ?? "");
        var confirmationDetail = _unconfirmedPowerAction is null ? null : IsAvailable(_state)
            ? $"Home Assistant still reports {_state!.State}."
            : "Home Assistant hasn’t reported a power state.";
        ToolTipService.SetToolTip(PowerOperationText, confirmationDetail);
        ToolTipService.SetToolTip(PowerStateDetail, confirmationDetail);
        PowerOperationText.Visibility = Show(powerStatus is not null);
        PlaybackStatus.Visibility = Show(powerStatus is null);
        UpdatePlaybackStatusLayout();
        UpdatePlaybackBars(powerStatus is null && _state?.State == "playing");

        if (_showPowerState == showPowerState) return;
        _showPowerState = showPowerState;
        ResizeMiniForPowerState();
    }

    private void UpdateControls(MediaPlayerState? state)
    {
        var on = state is not null && !IsPoweredDown(state);
        var canControl = on && _pendingPowerAction is null;
        PowerButton.Visibility = Show(on && Supports(MediaPlayerFeatures.TurnOff));
        PowerButton.IsEnabled = canControl;

        var isPlaying = state?.State is "playing" or "buffering";
        PlayButton.IsEnabled = canControl && Supports(isPlaying ? MediaPlayerFeatures.Pause : MediaPlayerFeatures.Play);
        PlayIcon.Glyph = isPlaying ? "\uE769" : "\uE768";
        SetButtonAction(PlayButton, isPlaying ? MediaPlayerAction.Pause : MediaPlayerAction.Play,
            isPlaying ? "Pause" : "Play");
        var canControlQueue = canControl && state!.CanUseQueueControls;
        PreviousButton.IsEnabled = canControlQueue && Supports(MediaPlayerFeatures.PreviousTrack);
        NextButton.IsEnabled = canControlQueue && Supports(MediaPlayerFeatures.NextTrack);
        StopButton.IsEnabled = canControl && Supports(MediaPlayerFeatures.Stop);
        ShuffleButton.IsEnabled = canControlQueue && Supports(MediaPlayerFeatures.ShuffleSet);
        ShuffleButton.IsChecked = state?.Shuffle == true;
        RepeatButton.IsEnabled = canControlQueue && Supports(MediaPlayerFeatures.RepeatSet);
        RepeatButton.IsChecked = state?.Repeat is "all" or "one";
        RepeatIcon.Glyph = state?.Repeat == "one" ? "\uE8ED" : "\uE8EE";
        var repeatStatus = state?.Repeat switch
        {
            "all" => "Repeat all",
            "one" => "Repeat one",
            _ => "Repeat off"
        };
        ToolTipService.SetToolTip(RepeatButton, repeatStatus);
        AutomationProperties.SetHelpText(RepeatButton, repeatStatus);

        var canMute = on && state?.IsMuted is not null && Supports(MediaPlayerFeatures.VolumeMute);
        var level = state?.Volume * 100;
        var canSetVolume = on && level is not null && Supports(MediaPlayerFeatures.VolumeSet);
        var canStepVolume = on && !canSetVolume && Supports(MediaPlayerFeatures.VolumeStep);
        var hasVolume = canMute || canSetVolume || canStepVolume;
        VolumeControls.Visibility = Show(hasVolume);
        MuteButton.Visibility = Show(canMute);
        MuteButton.IsEnabled = canControl;
        VolumeOnlyIcon.Visibility = Show(hasVolume && !canMute);
        var muted = state?.IsMuted == true;
        VolumeIcon.Glyph = muted ? "\uE74F" : "\uE767";
        SetButtonAction(MuteButton, MediaPlayerAction.Mute, muted ? "Unmute" : "Mute");
        VolumeSlider.Visibility = Show(canSetVolume);
        VolumeSteps.Visibility = Show(canStepVolume);
        VolumeValue.Visibility = Show(hasVolume && level is not null);
        _volumeInput.Update(100, level ?? 0, canControl && canSetVolume);
        foreach (var button in VolumeSteps.Children.OfType<Button>()) button.IsEnabled = canControl;

        OptionsButton.Visibility = Show(on && (HasSources(state!) || HasSoundModes(state!)));
        OptionsButton.IsEnabled = canControl;

        bool Supports(MediaPlayerFeatures feature) => state?.Supports(feature) == true;
    }

    private static void SetButtonAction(Button button, MediaPlayerAction action, string name)
    {
        if (AutomationProperties.GetName(button) != name)
        {
            AutomationProperties.SetName(button, name);
            ToolTipService.SetToolTip(button, name);
        }
        var tag = action.ToString();
        if (button.Tag as string != tag) button.Tag = tag;
    }

    private async void Command_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: string tag } || !Enum.TryParse<MediaPlayerAction>(tag, out var action)) return;
        await InvokeAsync(new(action, Enabled: action == MediaPlayerAction.Mute && _state?.IsMuted == false));
    }

    private async void Shuffle_Click(object sender, RoutedEventArgs args)
    {
        var enabled = _state?.Shuffle == true;
        ShuffleButton.IsChecked = enabled;
        if (_commandGate.CurrentCount != 0)
            await InvokeAsync(new(MediaPlayerAction.Shuffle, Enabled: !enabled));
    }

    private async void Repeat_Click(object sender, RoutedEventArgs args)
    {
        var mode = _state?.Repeat;
        RepeatButton.IsChecked = mode is "all" or "one";
        if (_commandGate.CurrentCount == 0) return;
        var next = mode switch { "all" => "one", "one" => "off", _ => "all" };
        await InvokeAsync(new(MediaPlayerAction.Repeat, Text: next));
    }

    private void Options_Click(object sender, RoutedEventArgs args)
    {
        if (_state is not { } state) return;
        var flyout = new MenuFlyout();
        if (HasSources(state))
            AddChoiceMenu("Source", MediaPlayerAction.SelectSource, state.Sources, state.Source);
        if (HasSoundModes(state))
            AddChoiceMenu("Sound mode", MediaPlayerAction.SelectSoundMode, state.SoundModes, state.SoundMode);
        if (flyout.Items.Count == 0) return;
        _optionsFlyout = flyout;
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_optionsFlyout, flyout)) _optionsFlyout = null;
        };
        flyout.ShowAt(OptionsButton);

        void AddChoiceMenu(string label, MediaPlayerAction action, IReadOnlyList<string> values, string? selected)
        {
            var choices = new MenuFlyoutSubItem { Text = label };
            foreach (var value in values)
            {
                var option = new RadioMenuFlyoutItem
                {
                    IsChecked = value == selected,
                    Text = value
                };
                option.Click += async (_, _) =>
                {
                    if (value != selected) await InvokeAsync(new(action, Text: value));
                };
                choices.Items.Add(option);
            }
            flyout.Items.Add(choices);
        }
    }

    private static bool HasSources(MediaPlayerState state) =>
        state.Supports(MediaPlayerFeatures.SelectSource) && state.Sources.Count != 0;

    private static bool HasSoundModes(MediaPlayerState state) =>
        state.Supports(MediaPlayerFeatures.SelectSoundMode) && state.SoundModes.Count != 0;

    private async Task InvokeAsync(MediaPlayerCommand command)
    {
        if (_entityId is not { } entityId || _playerLifetime is not { } lifetime || _state is null ||
            _pendingPowerAction is not null) return;
        var token = lifetime.Token;
        var track = (_state.ContentId, _state.Title);
        var isPowerCommand = command.Action is MediaPlayerAction.TurnOn or MediaPlayerAction.TurnOff;
        try
        {
            await _commandGate.WaitAsync(token);
            try
            {
                if (_state is not { } current || !IsAvailable(current) ||
                    (command.Action == MediaPlayerAction.SetVolume && !VolumeSlider.IsEnabled) ||
                    (!current.CanUseQueueControls && command.Action is MediaPlayerAction.Previous or
                        MediaPlayerAction.Next or MediaPlayerAction.Shuffle or MediaPlayerAction.Repeat) ||
                    (command.Action == MediaPlayerAction.Seek && track != (current.ContentId, current.Title)) ||
                    (isPowerCommand && IsPowerConfirmed(current, command.Action))) return;

                Feedback.IsOpen = false;
                if (isPowerCommand)
                {
                    _unconfirmedPowerAction = null;
                    _pendingPowerAction = command.Action;
                    RenderPlayerControls();
                    await InvokePowerAsync(entityId, command, token);
                }
                else
                {
                    await _session.InvokeMediaPlayerAsync(entityId, command, token);
                    // The regular poll reconciles volume without a second round trip for each step.
                    if (command.Action != MediaPlayerAction.SetVolume)
                        await RefreshPlayerAsync(entityId, token);
                }
            }
            finally
            {
                if (isPowerCommand && !token.IsCancellationRequested)
                {
                    _pendingPowerAction = null;
                    RenderPlayerControls();
                }
                _commandGate.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            AppLog.Write("Media player control", ex);
            ShowCommandFeedback(ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }
                ? "Sign in to control the player" : "Couldn’t control the player", InfoBarSeverity.Error);
        }
    }

    private async Task InvokePowerAsync(string entityId, MediaPlayerCommand command, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(PowerCommandTimeout);
        try
        {
            await _session.InvokeMediaPlayerAsync(entityId, command, deadline.Token);
            while (!IsPowerConfirmed(_state, command.Action))
            {
                await RefreshPlayerAsync(entityId, deadline.Token);
                if (IsPowerConfirmed(_state, command.Action)) return;
                await Task.Delay(PowerCheckInterval, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
        {
            if (!IsPowerConfirmed(_state, command.Action))
            {
                _unconfirmedPowerAction = command.Action;
                AppLog.Write("Media player power", $"{command.Action} unconfirmed; last state: {_state?.State ?? "unknown"}.");
            }
        }
    }

    private void ShowCommandFeedback(string title, InfoBarSeverity severity)
    {
        Feedback.Title = title;
        Feedback.Severity = severity;
        Feedback.IsOpen = true;
        if (_miniMode) DispatcherQueue.TryEnqueue(() => Feedback.StartBringIntoView());
    }
}
