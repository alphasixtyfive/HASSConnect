using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using HassConnect.Core;
using HassConnect.HomeAssistant;

namespace HassConnect.App.Services;

internal sealed record CameraOpenRequest(string EntityId, string? Title = null,
    Func<CancellationToken, Task<string?>>? LoadSnapshot = null, bool Automatic = false,
    bool StartMuted = false, TimeSpan? AutoCloseAfter = null);

internal sealed class NotificationService : IAsyncDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConcurrentDictionary<string, PendingAction> _actions = new();
    private readonly NotificationImageClient _images = new();
    private readonly NotificationImageCache _cache = new();
    private Settings _settings = new();
    private Credentials? _credentials;
    private CancellationTokenSource? _receiverStop;
    private Task? _receiver;
    private bool _initialized;
    private readonly WindowsNotifications _windows;
    private readonly DesktopActivation _activation;
    private readonly IPcCommandExecutor _pcCommands;
    private readonly ICustomCommandLauncher _customCommands;
    private readonly Func<CameraOpenRequest, CancellationToken, Task<bool>> _openCamera;
    private readonly Func<bool> _isUserActive;
    private bool _disposed;
    private readonly object _taskGate = new();
    private readonly List<Task> _backgroundTasks = [];

    public NotificationService(WindowsNotifications windows, DesktopActivation activation,
        IPcCommandExecutor pcCommands, ICustomCommandLauncher customCommands,
        Func<CameraOpenRequest, CancellationToken, Task<bool>> openCamera, Func<bool> isUserActive)
    {
        _windows = windows;
        _activation = activation;
        _pcCommands = pcCommands;
        _customCommands = customCommands;
        _openCamera = openCamera;
        _isUserActive = isUserActive;
        _activation.ActionInvoked += QueueAction;
    }

    public event Action? Changed;
    public bool Supported => WindowsNotifications.Supported;
    public bool Connected { get; private set; }
    public string Status { get; private set; } = "Off";

    public async Task ConfigureAsync(Settings settings, Credentials? credentials, CancellationToken ct)
    {
        await StopReceiverAsync();
        if (!ReferenceEquals(_credentials, credentials)) _actions.Clear();
        _settings = settings;
        _credentials = credentials;
        var receiverEnabled = settings.NotificationsEnabled || settings.PcControlEnabled;
        if (!receiverEnabled)
        {
            SetStatus("Off", false);
            try { await SetRemoteCapabilityAsync(settings, credentials, false, ct); }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or RegistrationRemovedException)
            {
                // Local disable takes effect even when Home Assistant is offline.
                if (ct.IsCancellationRequested) throw;
                AppLog.Write("Disable remote messages", ex);
            }
            return;
        }
        if (settings.NotificationsEnabled && !Supported)
        {
            SetStatus("Windows notifications are unavailable on this PC", false);
            throw new InvalidOperationException("Windows notifications are unavailable on this PC.");
        }
        if (settings.NotificationsEnabled)
        {
            try { await EnsureRegisteredAsync(); }
            catch
            {
                SetStatus("Windows notifications could not start", false);
                throw;
            }
        }
        if (credentials?.WebhookId is null)
        {
            SetStatus("Connect to Home Assistant", false);
            return;
        }
        ct.ThrowIfCancellationRequested();
        _receiverStop = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _receiver = RunAsync(settings, credentials, _receiverStop.Token);
    }

    public void UpdateOptions(Settings settings) => _settings = settings;

    public void TestCustomCommand(CustomCommandDefinition command) => _customCommands.Execute(command);

    public async Task DisableNotificationsAsync(Settings settings, Credentials? credentials, CancellationToken ct)
    {
        await ConfigureAsync(settings, credentials, ct);
        _actions.Clear();
        await _windows.ClearAsync();
    }

    public async Task TestAsync(Settings settings)
    {
        await EnsureRegisteredAsync();
        ShowNative(new("HASS Connect", "Notifications are working on this PC.", null, [], null), settings, null, []);
    }

    private async Task EnsureRegisteredAsync()
    {
        if (_initialized) return;
        _windows.Register();
        // Actions from an earlier process cannot be replayed.
        await _windows.ClearAsync();
        _initialized = true;
    }

    private Task RunAsync(Settings settings, Credentials credentials, CancellationToken ct) =>
        NotificationReceiver.RunAsync(
            token => SetRemoteCapabilityAsync(settings, credentials, true, token),
            (connected, token) => NotificationChannel.ReceiveAsync(ServerAddress.Parse(settings.ServerUrl), credentials,
                DeliverAsync, connected, ex => AppLog.Write("Remote message", ex.GetType().Name), token),
            state => SetStatus(state switch
            {
                NotificationConnectionState.Connected => "Connected",
                NotificationConnectionState.SignInRequired => "Update the access token in Settings",
                NotificationConnectionState.DeviceRemoved => "Device removed from Home Assistant",
                NotificationConnectionState.Reconnecting => "Reconnecting…",
                _ => "Connecting…"
            }, state == NotificationConnectionState.Connected),
            ex => AppLog.Write("Notification connection", ex.GetType().Name), ct);

    private async Task DeliverAsync(NotificationMessage message, CancellationToken ct)
    {
        var settings = _settings;
        var credentials = _credentials;
        if (credentials is null) return;
        if (message.Command is { } command)
        {
            if (command.Kind == PcCommandKind.Custom)
            {
                var configured = settings.CustomCommands.SingleOrDefault(candidate => candidate.Id == command.Id);
                if (settings.PcControlEnabled && configured?.Enabled == true)
                    ExecuteCustomCommand(configured);
                else
                    AppLog.Write("Custom command", "Ignored unknown or disabled command");
            }
            else if (settings.PcControlEnabled && settings.EnabledPcCommands.Contains(command.Id))
            {
                // The channel sends its receipt confirmation before dispatching commands.
                ExecutePcCommand(command);
            }
            else AppLog.Write("PC control", "Ignored while disabled");
            return;
        }
        if (!settings.NotificationsEnabled) return;
        if (message.IsClear)
        {
            await _windows.ClearAsync(WindowsTag(message.Tag!));
            RemoveActions(message.Tag!);
            return;
        }
        if (!CanShowIncomingNotification()) return;
        if (message.Camera is { } cameraEntity && message.CameraPopup && settings.CameraPopupsEnabled &&
            await _openCamera(new(cameraEntity, message.Title, message.Image is { } source
                ? token => DownloadImageAsync(settings, credentials, source, token) : null, Automatic: true,
                StartMuted: message.CameraMuted, AutoCloseAfter: message.CameraTimeout), ct))
        {
            if (message.Tag is { } tag)
            {
                RemoveActions(tag);
                await _windows.ClearAsync(WindowsTag(tag));
            }
            return;
        }
        var image = message.Image is { } imageSource ? await DownloadImageAsync(settings, credentials, imageSource, ct) : null;
        ct.ThrowIfCancellationRequested();
        if (!CanShowIncomingNotification()) return;
        var actions = new List<(string Title, string Argument)>();
        var activationTokens = new List<string>();
        foreach (var old in _actions.Where(pair => pair.Value.Created < DateTimeOffset.UtcNow.AddHours(-24))) _actions.TryRemove(old.Key, out _);
        var launchArgument = "open";
        if (message.Url is not null && _actions.Count < 100)
        {
            try
            {
                var link = NotificationLink.Resolve(ServerAddress.Parse(settings.ServerUrl), message.Url);
                launchArgument = AddAction("URI", link);
            }
            catch (InvalidDataException) { AppLog.Write("Notification link", "Unsupported body URL"); }
        }
        if (message.Camera is { } camera && (launchArgument == "open" || message.ShowCameraButton) && _actions.Count < 100)
        {
            var viewCamera = AddAction("", camera: new(camera, message.Title,
                image is { } snapshot ? _ => Task.FromResult<string?>(snapshot) : null));
            if (message.ShowCameraButton) actions.Add(("View live", viewCamera));
            if (launchArgument == "open") launchArgument = viewCamera;
        }
        foreach (var action in message.Actions)
        {
            if (actions.Count >= 3 || _actions.Count >= 100) break;
            Uri? link = null;
            if (action.Link is not null)
            {
                try { link = NotificationLink.Resolve(ServerAddress.Parse(settings.ServerUrl), action.Link); }
                catch (InvalidDataException) { AppLog.Write("Notification link", "Unsupported URL"); continue; }
            }
            actions.Add((action.Title, AddAction(action.Id, link)));
        }
        try
        {
            ShowNative(message, settings, image, actions, launchArgument);
            if (message.Tag is not null) RemoveActions(message.Tag, message.NotificationId);
        }
        catch
        {
            foreach (var token in activationTokens) _actions.TryRemove(token, out _);
            throw;
        }

        string AddAction(string id, Uri? link = null, CameraOpenRequest? camera = null)
        {
            var token = Guid.NewGuid().ToString("N");
            _actions[token] = new(id, settings, credentials, DateTimeOffset.UtcNow, message, link, camera);
            activationTokens.Add(token);
            return token;
        }
    }

    private bool CanShowIncomingNotification()
    {
        var settings = _settings;
        return settings.NotificationsEnabled && (!settings.NotificationsOnlyWhenActive || _isUserActive());
    }

    private async Task<string?> DownloadImageAsync(Settings settings, Credentials credentials, string source, CancellationToken ct)
    {
        try
        {
            var bytes = await _images.DownloadAsync(ServerAddress.Parse(settings.ServerUrl), credentials.AccessToken, source, ct);
            return await _cache.StoreAsync(bytes, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (HttpRequestException ex)
        {
            var detail = ex.StatusCode is { } status ? $"HTTP {(int)status}" : ex.HttpRequestError.ToString();
            AppLog.Write("Notification image", detail);
        }
        catch (OperationCanceledException) { AppLog.Write("Notification image", "Download timed out"); }
        catch (Exception ex) { AppLog.Write("Notification image", ex); }
        return null;
    }

    private void ShowNative(NotificationMessage message, Settings settings, string? image,
        IReadOnlyList<(string Title, string Argument)> actions, string launchArgument = "open")
        => _windows.Show(message, settings.NotificationSound, image, actions,
            message.Tag is null ? null : WindowsTag(message.Tag), launchArgument);

    private void QueueAction(string argument)
    {
        lock (_taskGate)
        {
            if (_disposed) return;
            _backgroundTasks.RemoveAll(task => task.IsCompleted);
            _backgroundTasks.Add(SendActionAsync(argument));
        }
    }

    private void ExecutePcCommand(PcCommand command)
    {
        try { _pcCommands.Execute(command); }
        catch (Exception exception)
        {
            var detail = exception is Win32Exception win32
                ? $"Win32 error {win32.NativeErrorCode}"
                : exception.GetType().Name;
            AppLog.Write("PC control", detail);
        }
    }

    private void ExecuteCustomCommand(CustomCommandDefinition command)
    {
        try
        {
            _customCommands.Execute(command);
            AppLog.Write("Custom command", $"Started {command.Id}");
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException or
            ArgumentException or InvalidDataException or InvalidOperationException)
        {
            var detail = exception is Win32Exception win32
                ? $"{command.Id}: Win32 error {win32.NativeErrorCode}"
                : $"{command.Id}: {exception.GetType().Name}";
            AppLog.Write("Custom command", detail);
        }
    }

    private async Task SendActionAsync(string argument)
    {
        try
        {
            if (_disposed || !_settings.NotificationsEnabled ||
                !_actions.TryRemove(argument, out var action) ||
                action.Created < DateTimeOffset.UtcNow.AddHours(-24) ||
                !ReferenceEquals(action.Credentials, _credentials)) return;
            if (action.Camera is { } camera)
            {
                await _openCamera(camera, _lifetime.Token);
                return;
            }
            if (action.Link is not null)
            {
                Process.Start(new ProcessStartInfo(action.Link.AbsoluteUri) { UseShellExecute = true });
                return;
            }
            using var client = new HaClient(ServerAddress.Parse(action.Settings.ServerUrl), action.Credentials.AccessToken);
            await client.SendNotificationActionAsync(action.Credentials.WebhookId!, action.Settings.DeviceId, action.Id, _lifetime.Token,
                action.Message.Tag, action.Message.NotificationId, action.Message.ActionData);
            SetStatus("Action sent to Home Assistant", Connected);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception ex)
        {
            AppLog.Write("Notification action", ex);
            SetStatus("Notification action could not be completed", Connected);
            try
            {
                ShowNative(new("Action not confirmed", "The action could not be completed. Check Home Assistant before trying again.", null, [], null), _settings, null, []);
            }
            catch (Exception displayError) { AppLog.Write("Action failure feedback", displayError.GetType().Name); }
        }
    }

    private async Task StopReceiverAsync()
    {
        if (_receiverStop is null) return;
        await _receiverStop.CancelAsync();
        if (_receiver is not null) await _receiver;
        _receiverStop.Dispose();
        _receiverStop = null;
        _receiver = null;
        Connected = false;
    }

    private static async Task SetRemoteCapabilityAsync(Settings settings, Credentials? credentials, bool enabled, CancellationToken ct)
    {
        if (credentials?.WebhookId is not { } webhook || string.IsNullOrWhiteSpace(settings.ServerUrl)) return;
        using var client = new HaClient(ServerAddress.Parse(settings.ServerUrl), credentials.AccessToken);
        await client.SetNotificationCapabilityAsync(webhook, settings, enabled, ct);
    }

    private void SetStatus(string status, bool connected)
    {
        Status = status;
        Connected = connected;
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        Task[] backgroundTasks;
        lock (_taskGate)
        {
            _disposed = true;
            _activation.ActionInvoked -= QueueAction;
            backgroundTasks = _backgroundTasks.ToArray();
        }
        await _lifetime.CancelAsync();
        await Task.WhenAll(backgroundTasks);
        await StopReceiverAsync();
        try { await _windows.ClearAsync(); }
        catch (Exception ex) { AppLog.Write("Notification cleanup", ex); }
        _actions.Clear();
        _images.Dispose();
        _lifetime.Dispose();
    }

    private static string WindowsTag(string tag) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tag)))[..32];

    private void RemoveActions(string tag, string? exceptNotificationId = null)
    {
        foreach (var pair in _actions.Where(pair => pair.Value.Message.Tag == tag && pair.Value.Message.NotificationId != exceptNotificationId))
            _actions.TryRemove(pair.Key, out _);
    }

    private sealed record PendingAction(string Id, Settings Settings, Credentials Credentials, DateTimeOffset Created,
        NotificationMessage Message, Uri? Link, CameraOpenRequest? Camera);
}
