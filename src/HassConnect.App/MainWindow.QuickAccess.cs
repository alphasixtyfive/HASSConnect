using HassConnect.App.Services;
using HassConnect.App.Views;
using HassConnect.Core;
using HassConnect.HomeAssistant;
using Microsoft.UI.Xaml;

namespace HassConnect.App;

public sealed partial class MainWindow
{
    private QuickAccessWindow? _quickAccessWindow;
    private bool _quickDialogOpen;
    private bool _quickShortcutSaving;
    private int _quickStateRequest;
    private int _quickInteractionGeneration;
    private CancellationTokenSource? _quickStateCancellation;
    private CancellationTokenSource? _quickMediaCancellation;

    private void InitializeQuickAccess()
    {
        QuickAccessPage.AddRequested += () => _ = ShowQuickActionDialogAsync(null);
        QuickAccessPage.EditRequested += index => _ = EditQuickActionAsync(index);
        QuickAccessPage.RemoveRequested += index => _ = RemoveQuickActionAsync(index);
        QuickAccessPage.DesktopShortcutRequested += CreateDesktopTileShortcut;
        QuickAccessPage.MoveRequested += (index, direction) => _ = MoveQuickActionAsync(index, direction);
        QuickAccessPage.ShortcutChanged += shortcut => _ = SetQuickAccessShortcutAsync(shortcut);
        if (!_tray.SetQuickAccessShortcut(_session?.Settings.QuickAccessShortcut))
            QuickAccessPage.SetShortcutStatus("Saved shortcut is in use. Choose another.");

        _quickAccessWindow = new QuickAccessWindow();
        _quickAccessWindow.Hidden += () =>
        {
            _quickStateCancellation?.Cancel();
            _quickMediaCancellation?.Cancel();
        };
        _quickAccessWindow.ActionRequested += (action, level) => _ = InvokeQuickActionAsync(action, level);
        _quickAccessWindow.EditRequested += () =>
        {
            ShowWindow();
            SelectPage("quick-access");
        };
        _quickAccessWindow.OpenHomeAssistantRequested += OpenHomeAssistant;
    }

    private void ShowQuickAccess(bool fromShortcut)
    {
        _quickInteractionGeneration++;
        if (_quickAccessWindow is null || _session is null) { ShowWindow(); return; }
        if (_quickAccessWindow.IsVisible) { _quickAccessWindow.Hide(); _quickStateRequest++; return; }
        _quickAccessWindow.SetTheme(Root.ActualTheme);
        var tiles = _session.Settings.QuickActions.Where(action => action.CameraEntityId is null).ToArray();
        if (fromShortcut)
            _quickAccessWindow.ShowFromShortcut(tiles, _session.Connected);
        else
            _quickAccessWindow.ShowNearTray(tiles, _session.Connected);
        if (!_session.Connected || tiles.Length == 0) return;
        _ = RefreshQuickActionStatesAsync();
        var mediaPlayers = tiles.Where(tile => tile.Operation == QuickActionPolicy.OpenMediaPlayer)
            .Select(tile => tile.EntityId).Distinct(StringComparer.Ordinal).ToArray();
        if (mediaPlayers.Length != 0) _ = WatchQuickMediaStatesAsync(_session, mediaPlayers);
    }

    private async Task WatchQuickMediaStatesAsync(SensorSession session, string[] entityIds)
    {
        using var lifetime = new CancellationTokenSource();
        _quickMediaCancellation = lifetime;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(4));
            do
            {
                await Task.WhenAll(entityIds.Select(RefreshPlayerAsync));
            } while (await timer.WaitForNextTickAsync(lifetime.Token));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_quickMediaCancellation, lifetime)) _quickMediaCancellation = null;
        }

        async Task RefreshPlayerAsync(string entityId)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            request.CancelAfter(TimeSpan.FromSeconds(5));
            MediaPlayerState? player = null;
            try { player = await session.GetMediaPlayerStateAsync(entityId, request.Token); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return; }
            catch (Exception) { }
            if (!lifetime.IsCancellationRequested) _quickAccessWindow?.SetMediaPlayerState(entityId, player);
        }
    }

    private async Task SetQuickAccessShortcutAsync(QuickAccessShortcut? shortcut)
    {
        if (_session is null || _quickShortcutSaving) return;
        if (!_tray.SetQuickAccessShortcut(shortcut))
        {
            QuickAccessPage.SetShortcutStatus("Shortcut is in use. Choose another.");
            return;
        }

        _quickShortcutSaving = true;
        var previous = _session.Settings.QuickAccessShortcut;
        try
        {
            await _session.SetQuickAccessShortcutAsync(shortcut);
            QuickAccessPage.SetShortcutStatus(null);
            Refresh();
        }
        catch (Exception ex)
        {
            _tray.SetQuickAccessShortcut(previous);
            QuickAccessPage.SetShortcutStatus(UserMessage(ex));
        }
        finally { _quickShortcutSaving = false; }
    }

    private async Task InvokeQuickActionAsync(QuickActionDefinition action, int? level)
    {
        if (_session is null || _quickAccessWindow is null) return;
        var generation = ++_quickInteractionGeneration;
        _quickStateCancellation?.Cancel();
        _quickStateRequest++; // Ignore any state request started before this command.
        try
        {
            if (QuickActionPolicy.OpensPopup(action.Operation))
            {
                var opened = OpenQuickActionWindow(action);
                if (opened) _quickAccessWindow.Hide();
                else _quickAccessWindow.ShowError("Connect to Home Assistant first.");
                return;
            }
            await _session.InvokeQuickActionAsync(action, level);
            if (!IsCurrentQuickInteraction(generation)) return;
            _quickAccessWindow.CompleteAction();
            await Task.Delay(700);
            if (!IsCurrentQuickInteraction(generation)) return;
            await RefreshQuickActionStatesAsync(preserveOptimistic: true);
            if (action.EntityId.Split('.')[0] is not ("script" or "scene" or "button"))
            {
                await Task.Delay(1500);
                if (IsCurrentQuickInteraction(generation)) await RefreshQuickActionStatesAsync();
            }
        }
        catch (Exception ex)
        {
            if (IsCurrentQuickInteraction(generation)) _quickAccessWindow.ShowError(UserMessage(ex));
        }
    }

    private bool IsCurrentQuickInteraction(int generation) =>
        generation == _quickInteractionGeneration && _quickAccessWindow?.IsVisible == true;

    private async Task RefreshQuickActionStatesAsync(bool preserveOptimistic = false)
    {
        if (_session is null || _quickAccessWindow is null) return;
        var request = ++_quickStateRequest;
        var generation = _quickInteractionGeneration;
        _quickStateCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _quickStateCancellation = cancellation;
        try
        {
            var states = await _session.GetQuickActionStatesAsync(
                _session.Settings.QuickActions.Where(action => action.CameraEntityId is null && !QuickActionPolicy.OpensPopup(action.Operation))
                    .Select(action => action.EntityId).Distinct().ToArray(), cancellation.Token);
            if (request == _quickStateRequest && IsCurrentQuickInteraction(generation))
                _quickAccessWindow.SetEntityStates(states, preserveOptimistic);
        }
        catch
        {
            if (request == _quickStateRequest && IsCurrentQuickInteraction(generation))
                _quickAccessWindow.SetEntityStates(null, preserveOptimistic);
        }
        finally
        {
            if (ReferenceEquals(_quickStateCancellation, cancellation)) _quickStateCancellation = null;
        }
    }

    private async Task MoveQuickActionAsync(int index, int direction)
    {
        if (_session is null) return;
        try { await _session.MoveQuickActionAsync(index, direction); }
        catch (Exception ex) { ShowError(UserMessage(ex)); }
        finally { Refresh(); }
    }

    private async Task RemoveQuickActionAsync(int index)
    {
        if (_session is null || index < 0 || index >= _session.Settings.QuickActions.Count) return;
        var action = _session.Settings.QuickActions[index];
        var hasCameraActions = action.Operation == QuickActionPolicy.ViewCamera &&
            _session.Settings.QuickActions.Any(item => item.CameraEntityId == action.EntityId);
        var message = hasCameraActions ? $"Remove “{action.Label}” and its camera actions?" : $"Remove “{action.Label}”?";
        var confirmed = await Views.DialogLayout.ShowConfirmationAsync(
            Root.XamlRoot, "Remove action?", message,
            "Remove", destructive: true);
        if (!confirmed) return;
        try { await _session.RemoveQuickActionAsync(index); }
        catch (Exception ex) { ShowError(UserMessage(ex)); }
        finally { Refresh(); }
    }

    private async Task EditQuickActionAsync(int index)
    {
        if (_session is not { } session || index < 0 || index >= session.Settings.QuickActions.Count) return;
        var tile = session.Settings.QuickActions[index];
        try
        {
            if (tile.Operation != QuickActionPolicy.ViewCamera)
            {
                await ShowQuickActionDialogAsync(index);
                return;
            }

            while (!_quitting)
            {
                var cameraIndex = session.Settings.QuickActions.ToList()
                    .FindIndex(action => action.Operation == QuickActionPolicy.ViewCamera && action.EntityId == tile.EntityId);
                if (cameraIndex < 0) return;
                var camera = session.Settings.QuickActions[cameraIndex];
                var next = await ShowQuickActionDialogAsync(cameraIndex);
                if (next is null) return;
                if (next is { Remove: true, Index: { } removeIndex })
                    await RemoveQuickActionAsync(removeIndex);
                else
                    await ShowQuickActionDialogAsync(next.Index, camera);
            }
        }
        catch (Exception ex) { ShowError(UserMessage(ex)); }
    }

    private async Task<CameraActionEdit?> ShowQuickActionDialogAsync(int? index, QuickActionDefinition? camera = null)
    {
        if (_session is null || _quickDialogOpen) return null;
        if (index is { } position && (position < 0 || position >= _session.Settings.QuickActions.Count)) return null;
        _quickDialogOpen = true;
        try
        {
            var editor = new QuickActionEditor(_session) { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme };
            return await editor.EditAsync(index, camera);
        }
        finally { _quickDialogOpen = false; }
    }
}
