using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.Graphics;

namespace HassConnect.App;

public sealed partial class MediaPlayerWindow
{
    internal const int DefaultWidth = 600;
    internal const int DefaultHeight = 740;
    private const int MiniPlaybackHeight = 200;
    private const int MiniPowerHeight = 138;
    private int MiniHeight => _showPowerState ? MiniPowerHeight : MiniPlaybackHeight;
    private (double Width, double Height) _fullSize = (DefaultWidth, DefaultHeight);
    private double _miniWidth = 420;
    private bool _miniMode;
    private bool _fullWasMaximized;
    private bool _miniResizePending;
    private RectInt32 _viewModeHitBounds;

    private void ConfigureTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        PlayerTitleBar.LayoutUpdated += PlayerTitleBar_LayoutUpdated;
        Activated += (_, args) => PlayerTitleBar.Opacity =
            args.WindowActivationState == WindowActivationState.Deactivated ? 0.62 : 1;
        Closed += (_, _) => PlayerTitleBar.LayoutUpdated -= PlayerTitleBar_LayoutUpdated;
    }

    private bool TryUpdateCaptionInsets(double scale)
    {
        var titleBar = AppWindow.TitleBar;
        var leftInset = titleBar.LeftInset;
        var rightInset = titleBar.RightInset;
        // Keep the last valid layout while Windows recalculates its caption metrics.
        if (!double.IsFinite(scale) || scale <= 0 || leftInset < 0 || rightInset < 0) return false;

        var left = new GridLength(leftInset / scale);
        var right = new GridLength(rightInset / scale);
        if (LeftCaptionInset.Width != left) LeftCaptionInset.Width = left;
        if (RightCaptionInset.Width != right) RightCaptionInset.Width = right;
        return true;
    }

    private void PlayerTitleBar_LayoutUpdated(object? sender, object args)
    {
        if (PlayerTitleBar.XamlRoot is not { } root || ViewModeButton.ActualWidth <= 0) return;
        var scale = root.RasterizationScale;
        if (!TryUpdateCaptionInsets(scale)) return;

        // Keep this button interactive while Windows handles the rest of the title bar.
        var bounds = ViewModeButton.TransformToVisual(null)
            .TransformBounds(new Rect(0, 0, ViewModeButton.ActualWidth, ViewModeButton.ActualHeight));
        var hitBounds = new RectInt32(
            (int)Math.Round(bounds.X * scale),
            (int)Math.Round(bounds.Y * scale),
            (int)Math.Round(bounds.Width * scale),
            (int)Math.Round(bounds.Height * scale));
        if (hitBounds.Equals(_viewModeHitBounds)) return;

        InputNonClientPointerSource.GetForWindowId(AppWindow.Id)
            .SetRegionRects(NonClientRegionKind.Passthrough, [hitBounds]);
        _viewModeHitBounds = hitBounds;
    }

    private void ViewMode_Click(object sender, RoutedEventArgs args)
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;

        var enteringMini = !_miniMode;
        if (enteringMini)
        {
            _fullWasMaximized = presenter.State == OverlappedPresenterState.Maximized;
            if (_fullWasMaximized) presenter.Restore(activateWindow: false);
        }

        var scale = Surface.XamlRoot?.RasterizationScale ?? 1;
        var size = AppWindow.Size;
        if (enteringMini) _fullSize = (size.Width / scale, size.Height / scale);
        else _miniWidth = size.Width / scale;

        _miniMode = enteringMini;
        _miniResizePending = false;
        ApplyModeLayout();
        UpdateWindowLimits();

        ResizeOnDisplay(_miniMode ? _miniWidth : _fullSize.Width, _miniMode ? MiniHeight : _fullSize.Height);
        if (!_miniMode && _fullWasMaximized) presenter.Maximize();

        ViewModeButton.Focus(FocusState.Programmatic);
    }

    private void ResizeOnDisplay(double widthDip, double heightDip)
    {
        var display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var scale = Surface.XamlRoot?.RasterizationScale ?? 1;
        var position = AppWindow.Position;
        var area = display.WorkArea;
        var width = FitToDisplay(widthDip, scale, area.Width);
        var height = FitToDisplay(heightDip, scale, area.Height);
        var x = Math.Clamp(position.X - display.OuterBounds.X, area.X, area.X + area.Width - width);
        var y = Math.Clamp(position.Y - display.OuterBounds.Y, area.Y, area.Y + area.Height - height);
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height), display);
    }

    private void ApplyModeLayout()
    {
        var action = _miniMode ? "Show library" : "Mini player";
        ViewModeIcon.Glyph = _miniMode ? "\uE93A" : "\uE90E";
        AutomationProperties.SetName(ViewModeButton, action);
        ToolTipService.SetToolTip(ViewModeButton, action);
        SetText(PlayerCaption, _miniMode ? PlayerName.Text : "Media player");
        PlayerName.Visibility = LibraryCard.Visibility = Show(!_miniMode);
        PlayerScroll.VerticalScrollBarVisibility = _miniMode ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        if (PlayerScroll.VerticalOffset > 0) PlayerScroll.ChangeView(null, 0, null, disableAnimation: true);

        Surface.Padding = _miniMode ? new Thickness(12, 6, 12, 8) : new Thickness(16, 10, 16, 16);
        Surface.RowSpacing = _miniMode ? 0 : 12;
        Grid.SetRow(DeviceControls, _miniMode ? 1 : 0);
        DeviceControls.Margin = _miniMode ? new Thickness(0, 5, 6, 0) : new Thickness(0, 0, 0, 12);
        Grid.SetColumnSpan(NowPlayingMetadata, _miniMode ? 1 : 2);
        NowPlayingMetadata.Margin = _miniMode ? new Thickness(10, 10, 4, 0) : new Thickness(10, 10, 10, 0);
        NowPlayingMetadata.ColumnSpacing = _miniMode ? 10 : 14;
        NowPlayingMetadata.MinHeight = _miniMode ? 58 : 0;
        var previousStatusSlot = _miniMode ? FullStatusSlot : MiniStatusSlot;
        var statusSlot = _miniMode ? MiniStatusSlot : FullStatusSlot;
        previousStatusSlot.Children.Remove(PlaybackStatusRow);
        statusSlot.Children.Add(PlaybackStatusRow);
        UpdatePlaybackStatusLayout();
        UpdateTrackContextVisibility();
        ArtworkFrame.Width = ArtworkFrame.Height = _miniMode ? 58 : 92;
        ArtworkFrame.VerticalAlignment = _miniMode ? VerticalAlignment.Top : VerticalAlignment.Center;
        TrackTitle.FontSize = _miniMode ? 17 : 20;
        TrackTitle.MaxLines = _miniMode ? 1 : 2;
        TrackDetails.FontSize = _miniMode ? 12 : 14;
        Timeline.Margin = _miniMode ? new Thickness(10, 2, 10, 2) : new Thickness(10, 5, 10, 4);

        TransportLayout.Margin = _miniMode ? new Thickness(0, 10, 0, 0) : new Thickness(0);
        TransportLayout.ColumnSpacing = _miniMode ? 8 : 16;
        TransportButtons.Spacing = _miniMode ? 2 : 4;
        VolumeControls.Width = _miniMode ? 142 : 174;
        VolumeControls.ColumnSpacing = _miniMode ? 4 : 6;
        VolumeValue.Width = _miniMode ? 31 : 34;
        VolumeValue.FontSize = _miniMode ? 12 : 14;

        var buttonSize = _miniMode ? 32 : 40;
        foreach (var control in TransportButtons.Children.Concat(VolumeSteps.Children).OfType<Control>())
            control.Width = control.Height = buttonSize;
        MuteButton.Width = MuteButton.Height = VolumeOnlyIcon.Width =
            OptionsButton.Width = OptionsButton.Height = PowerButton.Width = PowerButton.Height =
            TurnOnButton.MinHeight = buttonSize;
        PlayButton.CornerRadius = new CornerRadius(buttonSize / 2);
    }

    private void UpdatePlaybackStatusLayout()
    {
        var showDetails = TrackDetails.Text.Length != 0 &&
            (!_miniMode || PowerOperationText.Visibility != Visibility.Visible);
        TrackDetails.Visibility = Show(showDetails);
        PlaybackStatusRow.Margin = _miniMode && showDetails ? new Thickness(10, 0, 0, 0) : new Thickness(0);
    }

    private void UpdateTrackContextVisibility() => TrackContext.Visibility = Show(!_miniMode && TrackContext.Text.Length != 0);

    private void ResizeMiniForPowerState()
    {
        if (!_miniMode || AppWindow.Presenter is not OverlappedPresenter presenter) return;
        _miniResizePending = presenter.State == OverlappedPresenterState.Minimized;
        if (_miniResizePending) return;
        var width = AppWindow.Size.Width / (Surface.XamlRoot?.RasterizationScale ?? 1);
        UpdateWindowLimits();
        ResizeOnDisplay(width, MiniHeight);
    }

    private void UpdateWindowLimits()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        var scale = Surface.XamlRoot?.RasterizationScale ?? 1;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var minWidth = FitToDisplay(_miniMode ? 398 : 490, scale, area.Width);
        var minHeight = FitToDisplay(_miniMode ? MiniHeight : 485, scale, area.Height);
        int? maxWidth = _miniMode ? FitToDisplay(560, scale, area.Width) : null;
        int? maxHeight = _miniMode ? minHeight : null;

        // Release Mini's limits before returning to the larger Full minimum.
        if (presenter.PreferredMaximumWidth is { } previousWidth && (maxWidth is null || previousWidth < minWidth))
            presenter.PreferredMaximumWidth = null;
        if (presenter.PreferredMaximumHeight is { } previousHeight && (maxHeight is null || previousHeight < minHeight))
            presenter.PreferredMaximumHeight = null;
        if (presenter.PreferredMinimumWidth != minWidth) presenter.PreferredMinimumWidth = minWidth;
        if (presenter.PreferredMinimumHeight != minHeight) presenter.PreferredMinimumHeight = minHeight;
        if (presenter.PreferredMaximumWidth != maxWidth) presenter.PreferredMaximumWidth = maxWidth;
        if (presenter.PreferredMaximumHeight != maxHeight) presenter.PreferredMaximumHeight = maxHeight;
        if (presenter.IsMaximizable == _miniMode) presenter.IsMaximizable = !_miniMode;
    }

    private static int FitToDisplay(double size, double scale, int available) =>
        Math.Min((int)Math.Ceiling(size * scale), available);
}
