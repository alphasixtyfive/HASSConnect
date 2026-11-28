using HassConnect.App.Views;

namespace HassConnect.App;

public sealed partial class MediaPlayerWindow
{
    private MediaLibraryView? _library;

    private void ResetLibrary(string? entityId)
    {
        _library?.Stop();
        _library = entityId is null ? null : new MediaLibraryView(_session, _artworkLoader, entityId);
        LibraryHost.Content = _library;
    }
}
