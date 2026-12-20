using System.ComponentModel;
using HassConnect.App.Services;
using HassConnect.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace HassConnect.App.Views;

internal sealed record CameraActionEdit(int? Index = null, bool Remove = false);

public sealed partial class QuickActionEditor : ContentDialog
{
    private readonly SensorSession _session;
    private QuickEntityChoice[] _quickEntities = [];
    private readonly DispatcherQueueTimer _quickSearchTimer;
    private string? _selectedQuickEntityId;
    private string? _suggestedQuickLabel;
    private int? _editingQuickIndex;
    private string? _editingCameraEntityId;
    private bool _editingCameraTile;
    private bool _browseQuickEntities;
    private bool _quickSaving;

    internal QuickActionEditor(SensorSession session)
    {
        _session = session;
        InitializeComponent();
        _quickSearchTimer = DispatcherQueue.CreateTimer();
        _quickSearchTimer.Interval = TimeSpan.FromMilliseconds(180);
        _quickSearchTimer.IsRepeating = false;
        _quickSearchTimer.Tick += (_, _) => FilterQuickEntities();
    }

    internal async Task<CameraActionEdit?> EditAsync(int? index, QuickActionDefinition? camera)
    {
        using var loadCancellation = new CancellationTokenSource();
        CameraActionEdit? cameraAction = null;
        void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args) => loadCancellation.Cancel();
        Closed += OnDialogClosed;
        try
        {
            _editingQuickIndex = index;
            _editingCameraEntityId = camera?.EntityId;
            var existing = index is { } i ? _session.Settings.QuickActions[i] : null;
            _editingCameraTile = existing?.Operation == QuickActionPolicy.ViewCamera;
            _selectedQuickEntityId = existing?.EntityId;
            _browseQuickEntities = existing is null;
            Title = _editingCameraTile ? "Edit camera tile" : camera is null
                ? existing is null ? "Add tile" : "Edit tile"
                : existing is null ? "Add camera action" : "Edit camera action";
            SaveQuickActionButton.Content = existing is null ? "Add" : "Save";
            QuickActionError.Visibility = Visibility.Collapsed;
            QuickEntityStatus.Text = "Loading entities…";
            QuickEntityStatus.Visibility = Visibility.Visible;
            QuickEntitySearch.IsEnabled = QuickEntityTypeBox.IsEnabled = false;
            QuickActionLabelBox.Text = existing?.Label ?? "";
            QuickActionSizeBox.SelectedIndex = (int)(existing?.Size ?? QuickActionSize.Auto);
            QuickActionSizeOptions.Visibility = camera is null ? Visibility.Visible : Visibility.Collapsed;
            RequireConfirmationRow.IsOn = existing?.ShouldConfirm ?? false;
            QuickTileSettingsBackground.Visibility = _editingCameraTile ? Visibility.Visible : Visibility.Collapsed;
            QuickTileSettingsFields.Margin = _editingCameraTile ? new Thickness(12) : new Thickness(0);
            SelectedCameraRow.Visibility = _editingCameraTile ? Visibility.Visible : Visibility.Collapsed;
            SelectedCameraEntity.Text = _editingCameraTile ? _selectedQuickEntityId ?? "" : "";
            SetQuickEntityBrowser(open: !_editingCameraTile);
            QuickEntityTypeLabel.Visibility = QuickEntityTypeBox.Visibility = _editingCameraTile ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetColumnSpan(QuickEntitySearch, _editingCameraTile ? 2 : 1);
            QuickActionOperationOptions.Visibility = _editingCameraTile ? Visibility.Collapsed : Visibility.Visible;
            QuickActionOperationColumn.Width = _editingCameraTile ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            QuickActionIconPicker.Margin = _editingCameraTile ? new Thickness(0) : new Thickness(12, 0, 0, 0);
            QuickEntitySearch.Text = "";
            QuickEntityTypeBox.SelectedIndex = 0;
            QuickEntityList.ItemsSource = null;
            QuickEntityList.Visibility = Visibility.Collapsed;
            QuickActionIconPicker.SelectIcon(existing?.Icon);
            QuickActionIconPicker.SetEntity(existing?.EntityId, null);
            SetQuickOperations(null, existing?.Operation);
            SetCameraActionEditor(existing, selection =>
            {
                if (_quickSaving) return;
                cameraAction = selection;
                Hide();
            });

            var dialog = ShowAsync();
            try
            {
                var entities = await _session.GetQuickActionEntitiesAsync(loadCancellation.Token);
                if (loadCancellation.IsCancellationRequested) return cameraAction;
                _quickEntities = entities
                    .Where(entity => !_editingCameraTile || CameraEntityId.IsValid(entity.EntityId))
                    .Where(entity => camera is null || entity.Operations.Any(QuickActionPolicy.CanShowOnCamera))
                    .Select(entity => new QuickEntityChoice(entity)).ToArray();
                QuickEntitySearch.IsEnabled = QuickEntityTypeBox.IsEnabled = _quickEntities.Length > 0;
                FilterQuickEntities(preserveSelection: true);
            }
            catch (OperationCanceledException) when (loadCancellation.IsCancellationRequested) { return cameraAction; }
            catch (Exception ex)
            {
                if (loadCancellation.IsCancellationRequested) return cameraAction;
                QuickEntityStatus.Text = existing is null ? MainWindow.UserMessage(ex) :
                    "The entity list is unavailable. You can still edit the saved settings.";
                QuickEntityStatus.Visibility = Visibility.Visible;
            }
            await dialog;
            return cameraAction;
        }
        finally
        {
            Closed -= OnDialogClosed;
            loadCancellation.Cancel();
            _quickSearchTimer.Stop();
        }
    }

    private void SetCameraActionEditor(QuickActionDefinition? tile, Action<CameraActionEdit> select)
    {
        CameraActionEditor.Children.Clear();
        CameraActionEditor.Visibility = Visibility.Collapsed;
        if (tile is not { Operation: QuickActionPolicy.ViewCamera }) return;

        var actions = _session.Settings.QuickActions;
        var header = new Grid { ColumnSpacing = 8, Margin = new Thickness(12, 0, 12, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = "Camera actions",
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        });
        var add = new Button { Content = "Add action", Height = 32, IsEnabled = actions.Count < QuickActionPolicy.MaximumActions };
        AutomationProperties.SetAutomationId(add, "AddCameraActionButton");
        add.Click += (_, _) => select(new());
        Grid.SetColumn(add, 1);
        header.Children.Add(add);
        CameraActionEditor.Children.Add(header);

        var list = new StackPanel { Spacing = 6 };
        for (var i = 0; i < actions.Count; i++)
        {
            var action = actions[i];
            if (action.CameraEntityId != tile.EntityId) continue;
            var index = i;
            var row = new Grid { ColumnSpacing = 10, MinHeight = 36 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new IconSourceElement
            {
                IconSource = QuickActionIcons.SourceFor(action.Icon, action.EntityId, 16),
                Width = 16,
                Height = 16,
                VerticalAlignment = VerticalAlignment.Center
            });
            var label = new TextBlock { Text = action.Label, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            controls.Children.Add(QuickAccessSettingsView.CreateIconButton("\uE713", $"Edit {action.Label}", true,
                () => select(new(index))));
            controls.Children.Add(QuickAccessSettingsView.CreateIconButton("\uE74D", $"Remove {action.Label}", true,
                () => select(new(index, Remove: true))));
            Grid.SetColumn(controls, 2);
            row.Children.Add(controls);
            list.Children.Add(new Border
            {
                Style = (Style)Application.Current.Resources["Card"],
                Padding = new Thickness(11, 4, 11, 4),
                Child = row
            });
        }
        if (list.Children.Count != 0)
            CameraActionEditor.Children.Add(new ScrollViewer { Content = list, MaxHeight = 112 });
        CameraActionEditor.Visibility = Visibility.Visible;
    }

    private void SetQuickEntityBrowser(bool open)
    {
        QuickEntityBrowser.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ChangeCameraButton.Content = open ? "Done" : "Change";
    }

    private void ChangeCamera_Click(object sender, RoutedEventArgs args)
    {
        var open = QuickEntityBrowser.Visibility != Visibility.Visible;
        SetQuickEntityBrowser(open);
        if (!open) return;
        _browseQuickEntities = true;
        if (_quickEntities.Length > 0) FilterQuickEntities(preserveSelection: true);
        QuickEntitySearch.Focus(FocusState.Programmatic);
    }

    private List<QuickEntityChoice> FilterQuickEntities(bool preserveSelection = false)
    {
        var search = QuickEntitySearch.Text.Trim();
        var domain = (QuickEntityTypeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        var matches = new List<QuickEntityChoice>();
        foreach (var entity in _quickEntities)
        {
            if (!_browseQuickEntities && entity.EntityId != _selectedQuickEntityId ||
                domain.Length > 0 && entity.Domain != domain ||
                search.Length > 0 && !entity.Name.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                !entity.EntityId.Contains(search, StringComparison.OrdinalIgnoreCase))
                continue;
            matches.Add(entity);
        }
        QuickEntityList.Visibility = matches.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        QuickEntityList.ItemsSource = matches;
        QuickEntityList.SelectedItem = matches.FirstOrDefault(entity => entity.EntityId == _selectedQuickEntityId);
        if (QuickEntityList.SelectedItem is null && !preserveSelection && !_editingCameraTile)
        {
            _selectedQuickEntityId = null;
            QuickActionIconPicker.SetEntity(null, null);
            SetQuickOperations(null, null);
        }
        QuickEntityStatus.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (matches.Count == 0)
            QuickEntityStatus.Text = !_browseQuickEntities ? $"Saved entity unavailable ({_selectedQuickEntityId})" : _quickEntities.Length == 0
                ? "No supported entities found." : "No matches. Try another name or type.";
        return matches;
    }

    private void QuickEntitySearch_GotFocus(object sender, RoutedEventArgs args)
    {
        if (_browseQuickEntities || _quickEntities.Length == 0) return;
        _browseQuickEntities = true;
        FilterQuickEntities(preserveSelection: true);
    }

    private void QuickEntitySearch_TextChanged(object sender, TextChangedEventArgs args)
    {
        if (_quickEntities.Length == 0) return;
        _browseQuickEntities = true;
        _quickSearchTimer.Stop();
        _quickSearchTimer.Start();
    }

    private void QuickEntityType_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (_quickEntities.Length == 0) return;
        _browseQuickEntities = true;
        _quickSearchTimer.Stop();
        FilterQuickEntities();
    }

    private void QuickEntitySearch_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is not (Windows.System.VirtualKey.Down or Windows.System.VirtualKey.Enter)) return;
        _quickSearchTimer.Stop();
        var matches = FilterQuickEntities();
        if (matches.Count == 0) return;
        QuickEntityList.SelectedItem ??= matches[0];
        if (args.Key == Windows.System.VirtualKey.Down) QuickEntityList.Focus(FocusState.Programmatic);
        else QuickActionLabelBox.Focus(FocusState.Programmatic);
        args.Handled = true;
    }

    private void QuickEntityList_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        foreach (QuickEntityChoice removed in args.RemovedItems)
            removed.SeparatorOpacity = 0.35;
        foreach (QuickEntityChoice added in args.AddedItems)
            added.SeparatorOpacity = 0;
        if (QuickEntityList.SelectedItem is not QuickEntityChoice choice) return;
        var entity = choice.Entity;
        var changed = _selectedQuickEntityId != entity.EntityId;
        var original = _editingQuickIndex is { } index ? _session.Settings.QuickActions[index] : null;
        var operation = _selectedQuickEntityId == entity.EntityId ? SelectedQuickOperation :
            original?.EntityId == entity.EntityId ? original.Operation : null;
        if (string.IsNullOrWhiteSpace(QuickActionLabelBox.Text) || QuickActionLabelBox.Text == _suggestedQuickLabel)
            QuickActionLabelBox.Text = entity.Name;
        _selectedQuickEntityId = entity.EntityId;
        if (changed && _editingCameraEntityId is not null)
            RequireConfirmationRow.IsOn = original?.EntityId == entity.EntityId
                ? original.ShouldConfirm : QuickActionPolicy.DefaultConfirmation(entity.EntityId);
        _suggestedQuickLabel = entity.Name;
        QuickActionIconPicker.SetEntity(entity.EntityId, entity.Icon);
        SetQuickOperations(entity, operation);
        if (_editingCameraTile && changed)
        {
            SelectedCameraEntity.Text = entity.EntityId;
            SetQuickEntityBrowser(open: false);
        }
    }

    private void SetQuickOperations(QuickActionEntity? entity, string? selected)
    {
        RequireConfirmationRow.Visibility = _editingCameraEntityId is not null && _selectedQuickEntityId is not null
            ? Visibility.Visible : Visibility.Collapsed;
        QuickActionOperationBox.Items.Clear();
        // A saved action can be edited while its live capabilities are unavailable.
        var operations = entity?.Operations ?? (selected is null ? [] : [selected]);
        if (_editingCameraEntityId is not null)
            operations = operations.Where(QuickActionPolicy.CanShowOnCamera).ToArray();
        foreach (var operation in operations)
            QuickActionOperationBox.Items.Add(new ComboBoxItem
            {
                Content = QuickActionLabels.Operation(operation),
                Tag = operation
            });
        QuickActionOperationBox.IsEnabled = entity is not null && operations.Count > 0;
        QuickActionOperationBox.SelectedItem = selected is null
            ? QuickActionOperationBox.Items.FirstOrDefault()
            : QuickActionOperationBox.Items.Cast<ComboBoxItem>()
                .FirstOrDefault(item => (string)item.Tag == selected);
        QuickActionOperationBox.PlaceholderText = entity is not null && QuickActionOperationBox.Items.Count == 0
            ? "No actions" : selected is not null && QuickActionOperationBox.SelectedItem is null
                ? "Choose action" : "Choose entity";
        RefreshQuickActionSaveButton();
    }

    private void QuickActionOperation_Changed(object sender, SelectionChangedEventArgs args) => RefreshQuickActionSaveButton();

    private string? SelectedQuickOperation => (QuickActionOperationBox.SelectedItem as ComboBoxItem)?.Tag as string;

    private void RefreshQuickActionSaveButton() => SaveQuickActionButton.IsEnabled = !_quickSaving &&
        _selectedQuickEntityId is not null && QuickActionOperationBox.SelectedItem is not null;

    private async void SaveQuickAction_Click(object sender, RoutedEventArgs args)
    {
        if (_quickSaving) return;
        _quickSaving = true;
        SaveQuickActionButton.IsEnabled = false;
        try
        {
            var icon = QuickActionIconPicker.SelectedIcon;
            if (string.IsNullOrEmpty(icon))
                icon = _quickEntities.FirstOrDefault(entity => entity.EntityId == _selectedQuickEntityId)?.Entity.Icon;
            var size = _editingCameraEntityId is null ? (QuickActionSize)QuickActionSizeBox.SelectedIndex : QuickActionSize.Auto;
            var action = QuickActionPolicy.Create(_selectedQuickEntityId, QuickActionLabelBox.Text, icon, SelectedQuickOperation, size,
                _editingCameraEntityId, RequireConfirmationRow.IsOn);
            await _session.SaveQuickActionAsync(action, _editingQuickIndex);
            Hide();
        }
        catch (Exception ex)
        {
            QuickActionError.Text = ex is InvalidDataException ? ex.Message : MainWindow.UserMessage(ex);
            QuickActionError.Visibility = Visibility.Visible;
        }
        finally { _quickSaving = false; RefreshQuickActionSaveButton(); }
    }

    private void CancelQuickAction_Click(object sender, RoutedEventArgs args)
    {
        if (!_quickSaving) Hide();
    }
}

public sealed class QuickEntityChoice : INotifyPropertyChanged
{
    private double _separatorOpacity = 0.35;

    public QuickEntityChoice(QuickActionEntity entity)
    {
        Entity = entity;
        Glyph = QuickActionIcons.EntityGlyphFor(entity.Icon, entity.EntityId);
        Name = entity.Name;
        EntityId = entity.EntityId;
        Domain = EntityId[..EntityId.IndexOf('.')];
    }

    public QuickActionEntity Entity { get; }
    public string Glyph { get; }
    public string Name { get; }
    public string EntityId { get; }
    public string Domain { get; }

    public double SeparatorOpacity
    {
        get => _separatorOpacity;
        set
        {
            if (_separatorOpacity == value) return;
            _separatorOpacity = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SeparatorOpacity)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
