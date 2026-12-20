using HassConnect.App.Services;

namespace HassConnect.App;

public sealed partial class MainWindow
{
    private Task<bool> OpenCameraFromNotificationAsync(CameraOpenRequest request, CancellationToken ct)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                var settings = _session?.Settings;
                completion.TrySetResult(!ct.IsCancellationRequested && settings?.NotificationsEnabled == true &&
                    (!request.Automatic || settings.CameraPopupsEnabled &&
                        (!settings.NotificationsOnlyWhenActive || _session?.IsUserActive() == true)) &&
                    OpenLiveCamera(request));
            }
            catch (Exception ex)
            {
                AppLog.Write("Open camera popup", ex);
                completion.TrySetResult(false);
            }
        })) return Task.FromResult(false);
        return completion.Task.WaitAsync(ct);
    }

    private bool OpenLiveCamera(CameraOpenRequest request)
    {
        if (_quitting || _session is not { IsRegistered: true } session) return false;
        var preview = GetCameraPreview(session, request.Automatic);
        preview.OpenCamera(request);
        return true;
    }

    private CameraPreviewWindow GetCameraPreview(SensorSession session, bool automatic)
    {
        if (_cameraPreview is { } current) return current;
        var preview = new CameraPreviewWindow(session, Root.RequestedTheme);
        PositionPopup(preview, 664, 418, this, lowerRight: automatic);
        _cameraPreview = preview;
        preview.Closed += (_, _) => _cameraPreview = null;
        return preview;
    }
}
