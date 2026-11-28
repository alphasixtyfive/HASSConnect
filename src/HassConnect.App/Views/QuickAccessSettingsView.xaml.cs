using System.Runtime.InteropServices;
using HassConnect.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace HassConnect.App.Views;

public sealed partial class QuickAccessSettingsView : UserControl
{
    private QuickActionDefinition[] _displayedActions = [];
    private bool _registered;
    private bool _recordingShortcut;

    public event Action? AddRequested;
    public event Action<int>? EditRequested;
    public event Action<int>? RemoveRequested;
    public event Action<int>? DesktopShortcutRequested;
    public event Action<int, int>? MoveRequested;
    public event Action<QuickAccessShortcut?>? ShortcutChanged;

    public QuickAccessSettingsView() => InitializeComponent();

    public void Update(Settings settings, bool registered)
    {
        var actions = settings.QuickActions;
        if (!_displayedActions.SequenceEqual(actions) || _registered != registered)
        {
            _displayedActions = [.. actions];
            _registered = registered;
            RebuildRows();
        }

        CountText.Text = $"{actions.Count} of {QuickActionPolicy.MaximumActions} actions";
        AddButton.IsEnabled = registered && actions.Count < QuickActionPolicy.MaximumActions;
        StatusText.Visibility = registered ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Visibility = actions.Any(action => action.CameraEntityId is null) ? Visibility.Collapsed : Visibility.Visible;
        ShortcutValue.Text = QuickAccessShortcutPolicy.Display(settings.QuickAccessShortcut);
        ClearShortcutButton.IsEnabled = settings.QuickAccessShortcut is not null;
    }

    public void SetShortcutStatus(string? message)
    {
        ShortcutStatusText.Text = message ?? "";
        ShortcutStatusText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RecordShortcut_Click(object sender, RoutedEventArgs args)
    {
        _recordingShortcut = true;
        RecordShortcutButton.Content = "Press shortcut…";
        SetShortcutStatus("Press Ctrl + Shift or Alt + Shift with a letter or number. Esc cancels.");
        RecordShortcutButton.Focus(FocusState.Programmatic);
    }

    private void RecordShortcut_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!_recordingShortcut) return;
        if (args.Key == Windows.System.VirtualKey.Tab)
        {
            StopRecording();
            SetShortcutStatus(null);
            return;
        }

        args.Handled = true;
        if (args.Key == Windows.System.VirtualKey.Escape)
        {
            StopRecording();
            SetShortcutStatus(null);
            return;
        }

        var key = (int)args.Key;
        if (key is not (>= 'A' and <= 'Z') and not (>= '0' and <= '9')) return;
        var shortcut = new QuickAccessShortcut(key,
            GetKeyState(0x11) < 0, GetKeyState(0x12) < 0, GetKeyState(0x10) < 0);
        try { QuickAccessShortcutPolicy.Validate(shortcut); }
        catch (InvalidDataException ex)
        {
            SetShortcutStatus(ex.Message);
            return;
        }

        StopRecording();
        SetShortcutStatus(null);
        ShortcutChanged?.Invoke(shortcut);
    }

    private void RecordShortcut_LostFocus(object sender, RoutedEventArgs args)
    {
        if (!_recordingShortcut) return;
        StopRecording();
        SetShortcutStatus(null);
    }

    private void ClearShortcut_Click(object sender, RoutedEventArgs args)
    {
        StopRecording();
        SetShortcutStatus(null);
        ShortcutChanged?.Invoke(null);
    }

    private void StopRecording()
    {
        _recordingShortcut = false;
        RecordShortcutButton.Content = "Set shortcut";
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetKeyState(int virtualKey);

    private void RebuildRows()
    {
        ActionRows.Children.Clear();
        var tiles = Enumerable.Range(0, _displayedActions.Length)
            .Where(index => _displayedActions[index].CameraEntityId is null).ToArray();
        for (var index = 0; index < tiles.Length; index++)
        {
            var rowIndex = tiles[index];
            var action = _displayedActions[rowIndex];
            var size = action.Size == QuickActionSize.Auto ? "" : $" ({action.Size})";
            var rowActions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center
            };
            var editLabel = action.Operation == QuickActionPolicy.ViewCamera
                ? $"Edit camera tile for {action.Label}" : $"Edit {action.Label}";
            rowActions.Children.Add(CreateIconButton("\uE70F", editLabel, _registered,
                () => EditRequested?.Invoke(rowIndex)));
            var more = CreateIconButton("\uE712", $"More actions for {action.Label}", true);
            more.Flyout = CreateActionMenu(action, rowIndex, canMoveUp: index > 0, canMoveDown: index < tiles.Length - 1);
            rowActions.Children.Add(more);

            var row = new SettingsRow
            {
                Title = action.Label,
                ValueText = $"{QuickActionLabels.Operation(action.Operation)}{size}, {action.EntityId}",
                Icon = QuickActionIcons.SourceFor(action.Icon, action.EntityId, 18),
                AlwaysStackValue = true,
                TrailingContent = rowActions,
                ShowDivider = index < tiles.Length - 1
            };
            ToolTipService.SetToolTip(row, action.EntityId);
            AutomationProperties.SetHelpText(row, $"{index + 1} of {tiles.Length} in the tray popup.");
            ActionRows.Children.Add(row);
        }
    }

    private MenuFlyout CreateActionMenu(QuickActionDefinition action, int rowIndex, bool canMoveUp, bool canMoveDown)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(CreateMenuItem("Move up", canMoveUp, () => MoveRequested?.Invoke(rowIndex, -1)));
        menu.Items.Add(CreateMenuItem("Move down", canMoveDown, () => MoveRequested?.Invoke(rowIndex, 1)));
        if (QuickActionPolicy.OpensPopup(action.Operation))
            menu.Items.Add(CreateMenuItem("Create desktop shortcut", _registered,
                () => DesktopShortcutRequested?.Invoke(rowIndex)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(CreateMenuItem("Remove", true, () => RemoveRequested?.Invoke(rowIndex)));
        return menu;
    }

    private static MenuFlyoutItem CreateMenuItem(string text, bool enabled, Action clicked)
    {
        var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
        item.Click += (_, _) => clicked();
        return item;
    }

    internal static Button CreateIconButton(string glyph, string name, bool enabled, Action? clicked = null)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            Width = 32,
            Height = 32,
            MinWidth = 0,
            Padding = new Thickness(0),
            IsEnabled = enabled,
            UseSystemFocusVisuals = true,
            FocusVisualMargin = new Thickness(-2),
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        if (clicked is not null) button.Click += (_, _) => clicked();
        return button;
    }

    private void Add_Click(object sender, RoutedEventArgs args) => AddRequested?.Invoke();
}
