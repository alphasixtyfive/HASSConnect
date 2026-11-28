using HassConnect.App.Services;
using HassConnect.Core;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace HassConnect.App;

public sealed partial class MainWindow
{
    private bool _creatingDesktopShortcut;

    private bool OpenQuickActionWindow(QuickActionDefinition action) => action.Operation switch
    {
        QuickActionPolicy.ViewCamera => OpenLiveCamera(new(action.EntityId, action.Label)),
        QuickActionPolicy.OpenMediaPlayer => OpenMediaPlayer(action),
        _ => false
    };

    private async void CreateDesktopTileShortcut(int index)
    {
        if (_creatingDesktopShortcut || _session is not { } session ||
            index < 0 || index >= session.Settings.QuickActions.Count) return;
        var action = session.Settings.QuickActions[index];
        if (action.CameraEntityId is not null || !QuickActionPolicy.OpensPopup(action.Operation)) return;

        _creatingDesktopShortcut = true;
        try
        {
            var picker = new FileSavePicker(AppWindow.Id)
            {
                Title = "Create shortcut",
                SuggestedFolder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                SuggestedFileName = DesktopTileShortcut.SuggestedName(action),
                CommitButtonText = "Create",
                ShowOverwritePrompt = true
            };
            picker.FileTypeChoices.Add("Windows shortcut", [".lnk"]);
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;

            DesktopTileShortcut.Create(action, file.Path);
            ErrorBar.Severity = InfoBarSeverity.Success;
            ErrorBar.Message = $"Created {Path.GetFileNameWithoutExtension(file.Path)}.";
            ErrorBar.IsOpen = true;
            ErrorBar.StartBringIntoView();
        }
        catch (Exception ex)
        {
            AppLog.Write("Create desktop shortcut", ex);
            ShowError("Couldn’t create the shortcut.");
            ErrorBar.StartBringIntoView();
        }
        finally
        {
            _creatingDesktopShortcut = false;
        }
    }

    internal void OpenDesktopTile(string entityId)
    {
        if (_quitting) return;
        var action = _session?.Settings.QuickActions.FirstOrDefault(tile =>
            tile.CameraEntityId is null && tile.EntityId == entityId && QuickActionPolicy.OpensPopup(tile.Operation));
        if (action is null)
        {
            ShowDesktopTileError("This shortcut has no matching Quick Access tile.");
            return;
        }
        try
        {
            if (OpenQuickActionWindow(action)) _quickAccessWindow?.Hide();
            else ShowDesktopTileError("Connect to Home Assistant to open this tile.");
        }
        catch (Exception ex)
        {
            AppLog.Write("Open desktop tile", ex);
            ShowDesktopTileError("Couldn’t open the window for this tile.");
        }
    }

    private void ShowDesktopTileError(string message)
    {
        ShowWindow();
        SelectPage("quick-access");
        ShowError(message);
    }
}
