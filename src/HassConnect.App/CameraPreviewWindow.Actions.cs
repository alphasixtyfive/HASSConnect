using HassConnect.App.Services;
using HassConnect.App.Views;
using HassConnect.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace HassConnect.App;

public sealed partial class CameraPreviewWindow
{
    private sealed record CameraActionControl(QuickActionDefinition Action, Control Control,
        TextBlock? Label = null, TextBlock? Status = null);

    private QuickActionDefinition[] _cameraActions = [];
    private readonly List<CameraActionControl> _cameraActionControls = [];
    private Dictionary<string, QuickActionState?> _coverStates = [];
    private CancellationTokenSource? _cameraActionsLifetime;
    private int _coverStateRevision;
    private ContentDialog? _cameraActionDialog;
    private bool _cameraActionBusy;

    internal void RefreshCameraActions()
    {
        if (_request is not { } request) return;
        var actions = _session.Settings.QuickActions.Where(action => action.CameraEntityId == request.EntityId).ToArray();
        var actionsChanged = !_cameraActions.SequenceEqual(actions);
        if (actionsChanged || !_session.Connected) StopCameraActions();
        if (actionsChanged)
        {
            _cameraActions = actions;
            RebuildCameraActionControls();
        }
        if (_session.Connected && _cameraActionsLifetime is null && actions.Length != 0)
        {
            _cameraActionsLifetime = new();
            var covers = actions.Where(IsCoverAction).Select(action => action.EntityId).Distinct().ToArray();
            if (covers.Length > 0) _ = WatchCoverStatesAsync(covers, _cameraActionsLifetime.Token);
        }
        UpdateCameraActionAvailability();
    }

    private void RebuildCameraActionControls()
    {
        _cameraActionControls.Clear();
        CameraActionControls.Children.Clear();
        CameraActionOverlay.Visibility = _cameraActions.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_cameraActions is [var action])
        {
            var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
            var status = new TextBlock { FontSize = 12 };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(label);
            text.Children.Add(status);

            var content = new Grid { ColumnSpacing = 8 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.Children.Add(ActionIcon(action));
            Grid.SetColumn(text, 1);
            content.Children.Add(text);

            var button = new Button { Content = content, MaxWidth = 160, MinHeight = 36 };
            button.Click += async (_, _) => await InvokeCameraActionAsync(action);
            _cameraActionControls.Add(new(action, button, label, status));
            CameraActionControls.Children.Add(button);
        }
        else if (_cameraActions.Length > 1)
        {
            var menu = new MenuFlyout { Placement = FlyoutPlacementMode.Top };
            foreach (var item in _cameraActions)
            {
                var button = new MenuFlyoutItem { Icon = ActionIcon(item) };
                button.Click += async (_, _) => await InvokeCameraActionAsync(item);
                _cameraActionControls.Add(new(item, button));
                menu.Items.Add(button);
            }
            CameraActionControls.Children.Add(new DropDownButton { Content = "Actions", MinHeight = 36, Flyout = menu });
        }
    }

    private static IconSourceElement ActionIcon(QuickActionDefinition action) => new()
    {
        IconSource = QuickActionIcons.SourceFor(action.Icon, action.EntityId, 16),
        Width = 16,
        Height = 16,
        VerticalAlignment = VerticalAlignment.Center
    };

    private bool CanUseCameraActions => _isLive && _session.Connected && _cameraActionsLifetime is not null;

    private void UpdateCameraActionAvailability()
    {
        var canUse = CanUseCameraActions && !_cameraActionBusy;
        if (CameraActionControls.Children.FirstOrDefault() is DropDownButton menu)
            menu.IsEnabled = canUse;
        foreach (var control in _cameraActionControls)
        {
            var action = control.Action;
            var operation = CameraActionOperation(action);
            var label = CameraActionLabel(action, operation);
            var status = !IsCoverAction(action) ? null : _coverStates.TryGetValue(action.EntityId, out var state)
                ? QuickActionLabels.Status(action, state) : _session.Connected ? "Checking…" : "Offline";
            var description = status is null ? label : $"{label}, {status}";
            control.Control.IsEnabled = canUse && operation is not null;
            if (control.Control is MenuFlyoutItem item) item.Text = description;
            else if (control.Label is { } title && control.Status is { } detail)
            {
                title.Text = label;
                detail.Text = status ?? "";
                detail.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
                AutomationProperties.SetName(control.Control, description);
                ToolTipService.SetToolTip(control.Control, description);
            }
        }
    }

    private static bool IsCoverAction(QuickActionDefinition action) =>
        action.EntityId.StartsWith("cover.", StringComparison.Ordinal);

    private bool HasSeparateCloseAction(QuickActionDefinition action) => _cameraActions.Any(other =>
        other.EntityId == action.EntityId && other.Operation == QuickActionPolicy.CloseCover);

    private string? CameraActionOperation(QuickActionDefinition action) => IsCoverAction(action)
        ? QuickActionPolicy.ResolveCameraCoverOperation(action, _coverStates.GetValueOrDefault(action.EntityId), HasSeparateCloseAction(action))
        : action.Operation;

    private static string CameraActionLabel(QuickActionDefinition action, string? operation)
    {
        if (operation is null || operation == action.Operation) return action.Label;
        var name = action.Operation == QuickActionPolicy.OpenCover && action.Label.StartsWith("Open ", StringComparison.OrdinalIgnoreCase)
            ? action.Label["Open ".Length..] : action.Label;
        return $"{QuickActionLabels.Operation(operation)} {name}";
    }

    private async Task WatchCoverStatesAsync(string[] covers, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            do
            {
                if (_cameraActionBusy) continue;
                var revision = _coverStateRevision;
                var readings = await Task.WhenAll(covers.Select(ReadAsync));
                // A command can complete while a poll is still returning pre-command state.
                if (ct.IsCancellationRequested || revision != _coverStateRevision) continue;
                if (readings.All(reading => _coverStates.TryGetValue(reading.Id, out var state) && state == reading.State)) continue;
                _coverStates = readings.ToDictionary(reading => reading.Id, reading => reading.State);
                UpdateCameraActionAvailability();
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }

        async Task<(string Id, QuickActionState? State)> ReadAsync(string id)
        {
            try { return (id, await _session.GetCoverStateAsync(id, ct)); }
            catch (Exception) { return (id, null); }
        }
    }

    private void StopCameraActions()
    {
        using var stop = _cameraActionsLifetime;
        _cameraActionsLifetime = null;
        stop?.Cancel();
        _cameraActionDialog?.Hide();
        _coverStates.Clear();
    }

    private async Task InvokeCameraActionAsync(QuickActionDefinition action)
    {
        if (_cameraActionBusy || !CanUseCameraActions || _cameraActionsLifetime is not { } lifetime ||
            !_cameraActions.Contains(action) || CameraActionOperation(action) is not { } operation) return;
        var ct = lifetime.Token;
        var label = CameraActionLabel(action, operation);
        _cameraActionBusy = true;
        _coverStateRevision++;
        CameraActionFeedback.IsOpen = false;
        UpdateCameraActionAvailability();
        try
        {
            if (action.ShouldConfirm && !await ConfirmCameraActionAsync(label)) return;
            if (ct.IsCancellationRequested || !CanUseCameraActions) return;
            if (IsCoverAction(action))
            {
                var (sent, state) = await _session.InvokeCameraCoverActionAsync(action, operation, HasSeparateCloseAction(action), ct);
                if (ct.IsCancellationRequested) return;
                if (!sent)
                {
                    _coverStates[action.EntityId] = state;
                    ShowCameraActionFeedback(label, "The state changed. Nothing was sent.", InfoBarSeverity.Warning);
                    return;
                }
                _coverStates.Remove(action.EntityId);
                return;
            }
            await _session.InvokeQuickActionAsync(action, percentage: null, ct);
        }
        catch (Exception ex) when (IsCoverAction(action) && ex is OperationCanceledException or HttpRequestException)
        {
            if (ct.IsCancellationRequested) return;
            AppLog.Write("Camera action", ex);
            ShowCameraActionFeedback(label, "No confirmation from Home Assistant. Check the current state before trying again.",
                InfoBarSeverity.Warning);
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) ShowCameraActionFeedback(label, MainWindow.UserMessage(ex), InfoBarSeverity.Error);
        }
        finally
        {
            _cameraActionBusy = false;
            if (_request is not null) UpdateCameraActionAvailability();
        }
    }

    private async Task<bool> ConfirmCameraActionAsync(string label)
    {
        var dialog = _cameraActionDialog = new ContentDialog
        {
            XamlRoot = Surface.XamlRoot,
            Title = $"{label}?",
            PrimaryButtonText = label,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary; }
        finally { _cameraActionDialog = null; }
    }

    private void ShowCameraActionFeedback(string label, string message, InfoBarSeverity severity)
    {
        CameraActionFeedback.Title = label;
        CameraActionFeedback.Message = message;
        CameraActionFeedback.Severity = severity;
        CameraActionFeedback.IsOpen = true;
    }
}
