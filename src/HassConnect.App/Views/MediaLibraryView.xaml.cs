using System.Globalization;
using HassConnect.App.Services;
using HassConnect.HomeAssistant;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace HassConnect.App.Views;

public sealed partial class MediaLibraryView : UserControl
{
    private readonly SensorSession _session;
    private readonly MediaArtworkLoader _artwork;
    private readonly Dictionary<Image, CancellationTokenSource> _thumbnailLoads = [];
    private readonly string _entityId;
    private readonly List<LibraryPage> _pages = [];
    private readonly SymbolIcon _searchIcon = new(Symbol.Find);
    private CancellationTokenSource? _operation;
    private CancellationTokenSource? _searchRequest;
    private IReadOnlyList<MediaBrowseItem>? _searchResults;
    private string? _searchError;
    private MediaBrowseItem? _retryFolder;
    private bool _retryBrowse;
    private bool? _canBrowse;
    private bool _canPlay;
    private bool _canSearchPlayer;
    private bool _speaker;
    private bool _stopped;
    private string? _error;
    private bool IsBusy => _operation is not null;
    private string SearchQuery => SearchBox.Text.Trim();
    private LibraryPage? CurrentPage => _pages.LastOrDefault();

    private bool CanSearch(LibraryPage page)
    {
        if (page.SearchUnavailable) return false;
        if (page.Entry is null) return _canSearchPlayer;
        return page.Entry.IsMediaSource ? page.Folder.CanSearch == true : _canSearchPlayer && page.Folder.CanSearch != false;
    }

    internal MediaLibraryView(SensorSession session, MediaArtworkLoader artwork, string entityId)
    {
        InitializeComponent();
        _session = session;
        _artwork = artwork;
        _entityId = entityId;
        SearchBox.TextChanged += SearchBox_TextChanged;
        SearchBox.AddHandler(KeyDownEvent, new KeyEventHandler(SearchBox_KeyDown), handledEventsToo: true);
        UpdateControls();
    }

    internal void SetCapabilities(bool? canBrowse, bool canPlay, bool canSearchPlayer, bool? speaker)
    {
        var audioOnly = speaker ?? _speaker;
        if (_stopped || _canBrowse == canBrowse && _canPlay == canPlay && _canSearchPlayer == canSearchPlayer && _speaker == audioOnly)
            return;
        _canBrowse = canBrowse;
        _canPlay = canPlay;
        _canSearchPlayer = canSearchPlayer;
        _speaker = audioOnly;
        if (canBrowse != true || CurrentPage is { } page && !CanSearch(page)) ResetSearchResults();
        if (canBrowse == true && _pages.Count == 0 && !IsBusy && _error is null)
            _ = NavigateAsync(null);
        else
        {
            UpdateControls();
            RenderItems();
        }
    }

    internal void Stop()
    {
        _stopped = true;
        ResetSearchResults();
        var operation = _operation;
        _operation = null;
        operation?.Cancel();
        foreach (var load in _thumbnailLoads.Values.ToArray()) load.Cancel();
        _thumbnailLoads.Clear();
    }

    private Task NavigateAsync(MediaBrowseItem? folder) => RunAsync(async ct =>
    {
        var page = await _session.BrowseMediaAsync(_entityId, folder, ct);
        ct.ThrowIfCancellationRequested();
        _pages.Add(new(page, folder));
        ShowPage();
    }, "Couldn’t load this folder.", retryBrowse: true, folder: folder);

    private Task PlayAsync(MediaBrowseItem item) => RunAsync(
        ct => _session.PlayMediaAsync(_entityId, item, ct), "Couldn’t play this item.");

    private async Task RunAsync(Func<CancellationToken, Task> action, string error, bool retryBrowse = false,
        MediaBrowseItem? folder = null)
    {
        if (_stopped || _canBrowse != true || IsBusy) return;
        using var operation = new CancellationTokenSource();
        _operation = operation;
        ClearError();
        UpdateControls();
        try { await action(operation.Token); }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!ReferenceEquals(_operation, operation)) return;
            AppLog.Write("Media library", ex);
            _error = error;
            _retryBrowse = retryBrowse;
            _retryFolder = folder;
        }
        finally
        {
            if (ReferenceEquals(_operation, operation))
            {
                _operation = null;
                UpdateControls();
            }
        }
    }

    private void ShowPage()
    {
        var nested = _pages.Count > 1;
        var title = nested ? _pages[^1].Title : "Browse";
        var ancestors = nested
            ? string.Join(" › ", _pages.Skip(1).SkipLast(1).Select(page => page.Title).Prepend("Browse"))
            : "";
        PathLabel.Text = title;
        Grid.SetRow(PathLabel, nested ? 1 : 0);
        Grid.SetColumnSpan(PathLabel, nested ? 3 : 1);
        AncestorPath.Text = ancestors;
        AncestorPath.Visibility = Visible(nested);
        ToolTipService.SetToolTip(PathLabel, nested ? $"{ancestors} › {title}" : null);
        ResetSearchResults();
        SearchBox.Text = "";
        RenderItems(resetScroll: true);
    }

    private void UpdateControls()
    {
        var available = _canBrowse == true && !IsBusy;
        UpdateEmptyMessage();
        BackButton.Visibility = Visible(_pages.Count > 1);
        BackButton.IsEnabled = !IsBusy;
        Items.IsEnabled = available && _searchRequest is null;
        var canSearch = CurrentPage is { } page && CanSearch(page);
        var prompt = !canSearch ? "Filter this folder" : CurrentPage?.Entry is null ? "Search library" : "Search media";
        if (SearchBox.PlaceholderText != prompt)
        {
            SearchBox.PlaceholderText = prompt;
            AutomationProperties.SetName(SearchBox, prompt);
        }
        if (canSearch != (SearchBox.QueryIcon is not null)) SearchBox.QueryIcon = canSearch ? _searchIcon : null;
        SearchBox.IsEnabled = available && CurrentPage is { } current && (canSearch || VisibleItems(current.Folder.Items).Any());
        var loading = IsBusy || _searchRequest is not null;
        BrowseProgress.IsActive = loading;
        BrowseProgress.Visibility = Visible(loading);
        Feedback.Message = _error ?? _searchError ?? "";
        Feedback.IsOpen = _error is not null || _searchError is not null;
        RetryButton.Visibility = Visible(available && _retryBrowse);
    }

    private void RenderItems(bool resetScroll = false)
    {
        Items.ItemsSource = CurrentPage is { } page ? RowsForPage(page) : [];
        if (resetScroll && Items.Items.Count > 0) Items.ScrollIntoView(Items.Items[0]);
        UpdateEmptyMessage();
        var hiddenCount = _searchResults is null && _searchRequest is null ? CurrentPage?.Folder.HiddenCount ?? 0 : 0;
        HiddenMessage.Text = hiddenCount == 1 ? "Home Assistant omitted 1 item."
            : $"Home Assistant omitted {hiddenCount} items.";
        HiddenMessage.Visibility = Visible(hiddenCount > 0);
    }

    private MediaLibraryRow[] RowsForPage(LibraryPage page)
    {
        if (_searchRequest is not null) return [];
        if (_searchResults is { } results)
            return VisibleItems(results).Select(item => new MediaLibraryRow(item, _canPlay, item.Title, item.Thumbnail)).ToArray();

        var filter = CanSearch(page) ? "" : SearchQuery;
        MediaBrowseItem[] albumTracks = page.Entry?.MediaClass == "album"
            ? page.Folder.Items.Where(IsAlbumTrack).ToArray() : [];
        var sharedThumbnail = albumTracks.FirstOrDefault()?.Thumbnail;
        if (albumTracks.Length < 2 || albumTracks.Any(item => item.Thumbnail != sharedThumbnail))
            sharedThumbnail = null;
        var artistPage = page.Entry?.MediaClass == "artist";
        var artist = artistPage ? page.Title : albumTracks.Length > 1
            ? _pages.SkipLast(1).LastOrDefault(ancestor => ancestor.Entry?.MediaClass == "artist")?.Title
            : null;
        var prefix = artist is null ? null : $"{artist} - ";

        return VisibleItems(page.Folder.Items).Where(item =>
                CultureInfo.CurrentCulture.CompareInfo.IndexOf(item.Title, filter,
                    CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0)
            .Select(item =>
            {
                var albumTrack = albumTracks.Length > 0 && IsAlbumTrack(item);
                var title = item.Title;
                if ((albumTrack || artistPage && item.MediaClass == "album") &&
                    prefix is not null && title.Length > prefix.Length &&
                    title.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    title = title[prefix.Length..];
                var thumbnail = albumTrack && item.Thumbnail == sharedThumbnail ? null : item.Thumbnail;
                return new MediaLibraryRow(item, _canPlay, title, thumbnail);
            }).ToArray();
    }

    private IEnumerable<MediaBrowseItem> VisibleItems(IEnumerable<MediaBrowseItem> items)
    {
        var compatible = _speaker ? items.Select(item => item.ForSpeaker()) : items;
        return compatible.Where(item => item.CanExpand || _canPlay && item.CanPlay);
    }

    private static bool IsAlbumTrack(MediaBrowseItem item) =>
        !item.CanExpand && item.CanPlay && item.MediaClass is "track" or "music";

    private void UpdateEmptyMessage()
    {
        var message = _canBrowse switch
        {
            null => _pages.Count == 0 ? "Waiting for the player…" : null,
            false => _pages.Count == 0 ? "This player doesn’t provide a media library." : null,
            _ when _searchRequest is not null => null,
            _ when _searchResults is not null && Items.Items.Count == 0 => "No search results.",
            _ when CurrentPage is { } page && Items.Items.Count == 0 => !CanSearch(page) && SearchQuery.Length != 0
                ? "No matching items." : "This folder is empty.",
            _ => null
        };
        EmptyMessage.Text = message ?? "";
        EmptyMessage.Visibility = Visible(message is not null && !IsBusy);
    }

    private void ClearError()
    {
        _error = null;
        _retryBrowse = false;
        _retryFolder = null;
    }

    internal bool TryGoBack()
    {
        if (_pages.Count <= 1 || IsBusy) return false;
        _pages.RemoveAt(_pages.Count - 1);
        ClearError();
        ShowPage();
        UpdateControls();
        return true;
    }

    private void Back_Click(object sender, RoutedEventArgs args) => TryGoBack();

    internal bool TryFocusSearch()
    {
        return SearchBox.IsEnabled && SearchBox.Focus(FocusState.Keyboard);
    }

    internal bool TryClearSearch()
    {
        if (SearchBox.Text.Length == 0) return false;
        SearchBox.Text = "";
        return true;
    }

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs args)
    {
        // AutoSuggestBox also handles Escape, even when it has no suggestions.
        if (args.Key == VirtualKey.Escape && (TryClearSearch() || TryGoBack())) args.Handled = true;
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        var wasSearching = _searchRequest is not null || _searchResults is not null || _searchError is not null;
        ResetSearchResults();
        if (CurrentPage is not { } page || !CanSearch(page) || wasSearching) RenderItems(resetScroll: true);
        if (wasSearching) UpdateControls();
    }

    private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (_stopped || IsBusy || _canBrowse != true || CurrentPage is not { } page || !CanSearch(page) ||
            SearchQuery is not { Length: > 0 } query) return;

        ResetSearchResults();
        using var request = new CancellationTokenSource();
        _searchRequest = request;
        RenderItems();
        UpdateControls();
        try
        {
            var results = await _session.SearchMediaAsync(_entityId, page.Entry, query, request.Token);
            if (_searchRequest == request) _searchResults = results;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (NotSupportedException)
        {
            if (_searchRequest != request) return;
            page.SearchUnavailable = true;
            _searchError = "Media search is unavailable here. Showing matches from this folder.";
        }
        catch (Exception ex)
        {
            if (_searchRequest != request) return;
            AppLog.Write("Media search", ex);
            _searchError = "Couldn’t search this folder. Try again.";
        }
        finally
        {
            if (_searchRequest == request)
            {
                _searchRequest = null;
                RenderItems(resetScroll: true);
                UpdateControls();
            }
        }
    }

    private void ResetSearchResults()
    {
        var current = _searchRequest;
        _searchRequest = null;
        current?.Cancel();
        _searchResults = null;
        _searchError = null;
    }

    private void Thumbnail_Loaded(object sender, RoutedEventArgs args) => RefreshThumbnail((Image)sender);

    private void Thumbnail_Unloaded(object sender, RoutedEventArgs args) => CancelThumbnail((Image)sender);

    private void Thumbnail_ContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (sender.IsLoaded) RefreshThumbnail((Image)sender);
    }

    private async void RefreshThumbnail(Image target)
    {
        CancelThumbnail(target);
        target.Source = null;
        if (_stopped || target.DataContext is not MediaLibraryRow { Thumbnail: { Length: > 0 } path }) return;
        using var load = new CancellationTokenSource();
        _thumbnailLoads[target] = load;
        try
        {
            var image = await _artwork.LoadAsync(path, 92, load.Token);
            if (!load.IsCancellationRequested) target.Source = image;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or OperationCanceledException
            or InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            // The row keeps its media-type icon when an image is unavailable.
        }
        finally
        {
            if (_thumbnailLoads.GetValueOrDefault(target) == load) _thumbnailLoads.Remove(target);
        }
    }

    private void CancelThumbnail(Image target)
    {
        if (_thumbnailLoads.Remove(target, out var previous)) previous.Cancel();
    }

    private async void Retry_Click(object sender, RoutedEventArgs args) => await NavigateAsync(_retryFolder);

    private async void Item_Click(object sender, ItemClickEventArgs args)
    {
        if (args.ClickedItem is not MediaLibraryRow row) return;
        if (row.Item.CanExpand) await NavigateAsync(row.Item);
        else if (_canPlay && row.Item.CanPlay) await PlayAsync(row.Item);
    }

    private async void Play_Click(object sender, RoutedEventArgs args)
    {
        if (_canPlay && sender is Button { DataContext: MediaLibraryRow { Item: { } item } }) await PlayAsync(item);
    }

    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private sealed record LibraryPage(MediaBrowseFolder Folder, MediaBrowseItem? Entry)
    {
        public string Title => string.IsNullOrWhiteSpace(Folder.Title) ? Entry?.Title ?? "Media library" : Folder.Title;
        public bool SearchUnavailable { get; set; }
    }
}

public sealed class ThumbnailFallbackVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is ImageSource ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

public sealed record MediaLibraryRow(MediaBrowseItem Item, bool PlayerCanPlay, string Title, string? ProviderThumbnail)
{
    // Media source apps are navigation entries with a standard folder glyph.
    public string? Thumbnail => Item is { CanExpand: true, IsMediaSource: true, MediaClass: "app" }
        ? null : ProviderThumbnail;

    public string Subtitle => FormatSubtitle(Item.TrackDetails);
    public Visibility SubtitleVisibility => Subtitle.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public string AccessibleLabel => Subtitle.Length == 0 ? Item.Title : $"{Item.Title}, {Subtitle}";
    public string PlayLabel => $"Play {AccessibleLabel}";

    public override string ToString() => AccessibleLabel;

    private static string FormatSubtitle(MediaTrackDetails? details)
    {
        if (details is null) return "";
        var release = details.Album ?? details.AlbumEdition;
        if (details.Album is { } album && details.AlbumEdition is { } edition &&
            !album.Contains(edition, StringComparison.OrdinalIgnoreCase))
            release = $"{album} ({edition})";
        return details.Version is { } version && release is not null ? $"{version} — {release}" : details.Version ?? release ?? "";
    }
    public Visibility ExtraPlayVisibility => PlayerCanPlay && Item.CanExpand && Item.CanPlay
        ? Visibility.Visible : Visibility.Collapsed;
    public string Glyph => Item switch
    {
        { CanExpand: true, MediaClass: "app", ContentId: "media-source://radio_browser" or "media-source://radio_browser/" }
            => "\uE93E", // Streaming
        { CanExpand: true, MediaClass: "app", ContentId: "media-source://tts" or "media-source://tts/" }
            => "\uEFA9", // Speech
        { CanExpand: true } => "\uE8B7",
        { MediaClass: "movie" or "video" or "episode" } => "\uE714",
        { MediaClass: "image" } => "\uEB9F",
        { MediaClass: "track" or "music" or "podcast" } => "\uE8D6",
        _ => "\uE768"
    };
}
