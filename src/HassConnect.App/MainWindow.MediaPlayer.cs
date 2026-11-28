using HassConnect.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace HassConnect.App;

public sealed partial class MainWindow
{
    private MediaPlayerWindow? _mediaPlayer;
    private object? _mediaPlayerConnection;

    private bool OpenMediaPlayer(QuickActionDefinition action)
    {
        if (_quitting || _session is not { IsRegistered: true, MediaConnectionIdentity: { } connection } session)
            return false;
        if (!ReferenceEquals(_mediaPlayerConnection, connection)) _mediaPlayer?.Close();
        if (_mediaPlayer is null)
        {
            var player = new MediaPlayerWindow(session, Root.RequestedTheme);
            var anchor = _quickAccessWindow is { IsVisible: true } tray ? tray : (Window)this;
            PositionPopup(player, MediaPlayerWindow.DefaultWidth, MediaPlayerWindow.DefaultHeight, anchor);
            _mediaPlayer = player;
            _mediaPlayerConnection = connection;
            player.Closed += (_, _) =>
            {
                _mediaPlayer = null;
                _mediaPlayerConnection = null;
            };
        }
        _mediaPlayer.OpenPlayer(action.EntityId, action.Label);
        return true;
    }

    private void PositionPopup(Window popup, int widthDip, int heightDip, Window anchor, bool lowerRight = false)
    {
        var scale = (anchor.Content as FrameworkElement)?.XamlRoot?.RasterizationScale
            ?? Math.Max(96u, GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(anchor))) / 96d;
        var display = DisplayArea.GetFromWindowId(anchor.AppWindow.Id, DisplayAreaFallback.Primary);
        var work = display.WorkArea;
        var width = Math.Min((int)(widthDip * scale), work.Width);
        var height = Math.Min((int)(heightDip * scale), work.Height);
        var margin = (int)(20 * scale);
        var left = lowerRight ? Math.Max(0, work.Width - width - margin) : (work.Width - width) / 2;
        var top = lowerRight ? Math.Max(0, work.Height - height - margin) : (work.Height - height) / 2;
        popup.AppWindow.MoveAndResize(new RectInt32(work.X + left, work.Y + top, width, height), display);
    }
}
