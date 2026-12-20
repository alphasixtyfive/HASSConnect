using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using HassConnect.Core;
using HassConnect.HomeAssistant;

namespace HassConnect.App.Services;

internal enum SessionState { Disconnected, Connecting, Connected, Paused, Reconnecting, Failed, SignInRequired, DeviceRemoved }

internal sealed partial class SensorSession : IAsyncDisposable
{
    private sealed record QuickActionConnection(Uri Server, string AccessToken);

    private readonly SettingsStore _store;
    private readonly DisplayStateMonitor _display;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _quickActionGate = new(1, 1);
    private readonly SemaphoreSlim _publishRequested = new(0, 1);
    private CancellationTokenSource? _reportStop;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _loop;
    private readonly Task _messageReceiverStartup;
    private readonly NotificationService _notifications;
    private HaClient? _client;
    private QuickActionConnection? _quickActionConnection;
    private Credentials? _credentials;
    private Settings _settings;
    private bool _suspended;
    private readonly Dictionary<string, object?> _values = [];
    private readonly HashSet<string> _sensorErrors = [];

    public event Action? Changed;
    public Settings Settings => _settings;
    public SessionState State { get; private set; } = SessionState.Disconnected;
    public string Status => State switch
    {
        SessionState.Connecting => "Connecting",
        SessionState.Connected => "Connected",
        SessionState.Paused => "Paused",
        SessionState.Reconnecting => "Reconnecting",
        SessionState.Failed => "Connection failed",
        SessionState.SignInRequired => "Sign-in required",
        SessionState.DeviceRemoved => "Device removed",
        _ => "Not connected"
    };
    public string Detail { get; private set; } = "Connect to Home Assistant to start sharing sensors.";
    public DateTimeOffset? LastReported { get; private set; }
    public bool Connected { get; private set; }
    public bool Paused => !_settings.ShareSensors;
    public string RemoteMessageStatus => _notifications.Status;
    public bool RemoteMessagesConnected => _notifications.Connected;
    public bool NotificationsSupported => _notifications.Supported;
    public bool IsRegistered => _credentials?.WebhookId is not null;
    public string? RecoveryMessage => _store.RecoveryMessage;
    internal string? GetSavedAccessToken() => _credentials?.AccessToken;
    public IReadOnlyDictionary<string, object?> Values => new Dictionary<string, object?>(_values);

    public SensorSession(SettingsStore store, nint window, NotificationService notifications)
    {
        _notifications = notifications;
        _store = store;
        _settings = store.LoadSettings();
        _credentials = store.LoadCredentials();
        _display = new DisplayStateMonitor(window);
        if (_settings.NotificationsOnlyWhenActive) StartDisplayMonitor();
        if (_credentials?.WebhookId is not null && !string.IsNullOrWhiteSpace(_settings.ServerUrl))
        {
            var server = ServerAddress.Parse(_settings.ServerUrl);
            _client = new HaClient(server, _credentials.AccessToken);
            _quickActionConnection = new(server, _credentials.AccessToken);
        }
        _notifications.Changed += () => Changed?.Invoke();
        _loop = RunAsync(_lifetime.Token);
        _messageReceiverStartup = StartMessageReceiverAsync(_lifetime.Token);
    }

    public async Task ConnectAsync(string url, string deviceName, string token)
    {
        if (string.IsNullOrWhiteSpace(deviceName)) throw new ArgumentException("Enter a device name.", nameof(deviceName));
        var server = ServerAddress.Parse(url);
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            if (_credentials?.WebhookId is not null && !string.IsNullOrEmpty(_settings.ServerUrl) &&
                !ServerAddress.SameOrigin(server, ServerAddress.Parse(_settings.ServerUrl)))
                throw new InvalidOperationException("This installation is paired with another server. Remove its device and reset the connection before changing servers.");
            var credential = string.IsNullOrWhiteSpace(token) ? _credentials?.AccessToken : token.Trim();
            if (string.IsNullOrWhiteSpace(credential)) throw new ArgumentException("Enter a Home Assistant access token.", nameof(token));
            SetStatus(SessionState.Connecting, "Checking the connection…", false);
            var next = _settings with { ServerUrl = server.AbsoluteUri, DeviceName = deviceName.Trim() };
            var client = new HaClient(server, credential);
            try
            {
                await client.ValidateAsync(_lifetime.Token);
                var webhook = _credentials?.WebhookId;
                if (webhook is null) webhook = await client.RegisterAsync(next, _lifetime.Token);
                else
                {
                    try { await client.WebhookAsync(webhook, "get_config", new { }, _lifetime.Token); }
                    catch (RegistrationRemovedException)
                    {
                        // Only an explicit Connect action can recreate a removed device.
                        webhook = await client.RegisterAsync(next, _lifetime.Token);
                    }
                }
                var credentials = new Credentials(credential, webhook);
                _store.SaveConnection(next, credentials);
                _client?.Dispose();
                _client = client;
                _credentials = credentials;
                _settings = next;
                Volatile.Write(ref _quickActionConnection, new(server, credential));
                _suspended = false;
            }
            catch { client.Dispose(); throw; }
            RequestPublish();
            try { await _notifications.ConfigureAsync(_settings, _credentials, _lifetime.Token); }
            catch (Exception ex) when (ex is not OperationCanceledException) { AppLog.Write("Notification startup", ex); }
        }
        catch (Exception ex)
        {
            var authenticationFailed = ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden };
            SetStatus(authenticationFailed ? SessionState.SignInRequired : SessionState.Failed,
                ex is ArgumentException or InvalidOperationException ? ex.Message : ConnectionErrorMessage.Describe(ex), false);
            throw;
        }
        finally { _gate.Release(); }
    }

    public Task SetEnabledAsync(string id, bool enabled) => SetSensorChoicesAsync([id], enabled);

    public Task SetDriveSensorsEnabledAsync(IReadOnlyCollection<string> ids, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (!DriveSensor.IsPair(ids.Distinct(StringComparer.Ordinal).ToArray()))
            throw new ArgumentException("Choose a drive's usage and free-space sensors.", nameof(ids));
        return SetSensorChoicesAsync(ids, enabled);
    }

    private async Task SetSensorChoicesAsync(IReadOnlyCollection<string> ids, bool enabled)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            var available = AvailableSensors().Select(sensor => sensor.Id).ToHashSet(StringComparer.Ordinal);
            if (ids.Any(id => !available.Contains(id)))
                throw new InvalidOperationException("That sensor is no longer available on this PC.");
            var sensors = new HashSet<string>(_settings.EnabledSensors, StringComparer.Ordinal);
            var pending = new Dictionary<string, bool>(_settings.PendingSensorChanges, StringComparer.Ordinal);
            foreach (var id in ids)
            {
                if (enabled) sensors.Add(id); else sensors.Remove(id);
                pending[id] = enabled;
            }
            SaveSettings(_settings with { EnabledSensors = sensors, PendingSensorChanges = pending });
            foreach (var id in ids)
            {
                _values.Remove(id);
                ResetSensor(id);
            }
            RequestPublish();
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task SetPausedAsync(bool paused)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            SaveSettings(_settings with { ShareSensors = !paused });
            foreach (var sensor in AvailableSensors()) ResetSensor(sensor.Id);
            RequestPublish();
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task ResetConnectionAsync()
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            var next = _settings with { ServerUrl = "", HomeAssistantPath = "", CameraPopupsEnabled = false };
            _store.SaveConnection(next, null);
            _reportStop?.Cancel();
            _settings = next;
            _credentials = null;
            _client?.Dispose();
            _client = null;
            Volatile.Write(ref _quickActionConnection, null);
            _suspended = false;
            _values.Clear();
            LastReported = null;
            foreach (var sensor in AvailableSensors()) ResetSensor(sensor.Id);
            await _notifications.ConfigureAsync(next, null, _lifetime.Token);
            SetStatus(SessionState.Disconnected, "Enter your Home Assistant address and access token.", false);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    private void RequestPublish()
    {
        _reportStop?.Cancel();
        if (_publishRequested.CurrentCount == 0) _publishRequested.Release();
    }

    public async Task SetThemeAsync(string theme)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try { SaveSettings(_settings with { Theme = theme }); }
        finally { _gate.Release(); }
    }

    public async Task ImportSettingsAsync(SettingsTransfer transfer)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            var next = transfer.ApplyTo(_settings);
            var changed = new HashSet<string>(_settings.EnabledSensors, StringComparer.Ordinal);
            changed.SymmetricExceptWith(next.EnabledSensors);
            if (next.ShareSensors != _settings.ShareSensors)
                changed.UnionWith(AvailableSensors().Select(sensor => sensor.Id));
            SaveSettings(next);
            foreach (var id in changed)
            {
                _values.Remove(id);
                ResetSensor(id);
            }
            _notifications.UpdateOptions(_settings);
            RequestPublish();
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task<IReadOnlyList<HomeAssistantDashboard>> GetDashboardsAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var connection = QuickActionConnectionOrThrow();
        return await DashboardCatalog.GetAsync(connection.Server, connection.AccessToken, linked.Token);
    }

    public async Task<Uri> GetCameraStreamAsync(string entityId, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var connection = QuickActionConnectionOrThrow();
        using var client = new HaClient(connection.Server, connection.AccessToken);
        return await client.GetCameraStreamAsync(entityId, linked.Token);
    }

    public async Task<CameraWebRtcSignaling?> OpenCameraWebRtcAsync(string entityId, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var connection = QuickActionConnectionOrThrow();
        using var client = new HaClient(connection.Server, connection.AccessToken);
        return await client.OpenCameraWebRtcAsync(entityId, linked.Token);
    }

    public async Task OpenCameraAudioAsync(string entityId, bool microphoneEnabled, Func<bool> speakerEnabled,
        Action connected, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        await CameraAudio.RunAsync(QuickActionConnectionOrThrow().Server, entityId, microphoneEnabled, speakerEnabled,
            connected, linked.Token);
    }

    public async Task SetHomeAssistantPathAsync(string? path)
    {
        var normalized = HomeAssistantNavigation.NormalizePath(path);
        await _gate.WaitAsync(_lifetime.Token);
        try { SaveSettings(_settings with { HomeAssistantPath = normalized }); }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task SetQuickAccessShortcutAsync(QuickAccessShortcut? shortcut)
    {
        var validated = QuickAccessShortcutPolicy.Validate(shortcut);
        await _gate.WaitAsync(_lifetime.Token);
        try { SaveSettings(_settings with { QuickAccessShortcut = validated }); }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task<IReadOnlyList<QuickActionEntity>> GetQuickActionEntitiesAsync(
        CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var connection = QuickActionConnectionOrThrow();
        using var client = new HaClient(connection.Server, connection.AccessToken);
        return await client.GetQuickActionEntitiesAsync(linked.Token);
    }

    public async Task<IReadOnlyDictionary<string, QuickActionState>> GetQuickActionStatesAsync(
        IReadOnlyCollection<string> entityIds, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var connection = QuickActionConnectionOrThrow();
        using var client = new HaClient(connection.Server, connection.AccessToken);
        return await client.GetQuickActionStatesAsync(entityIds, linked.Token);
    }

    public async Task<QuickActionState?> GetCoverStateAsync(string entityId, CancellationToken ct)
    {
        var connection = QuickActionConnectionOrThrow();
        using var client = new HaClient(connection.Server, connection.AccessToken);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, ct);
        var state = await ReadCoverStateAsync(client, entityId, linked.Token);
        return IsQuickActionConnectionCurrent(connection) ? state : null;
    }

    public Task InvokeQuickActionAsync(QuickActionDefinition action, int? percentage, CancellationToken ct = default) =>
        SendQuickActionAsync(action, percentage, ct);

    public Task<(bool Sent, QuickActionState? State)> InvokeCameraCoverActionAsync(QuickActionDefinition action,
        string operation, bool hasSeparateCloseAction, CancellationToken ct) =>
        SendQuickActionAsync(action, null, ct, (operation, hasSeparateCloseAction));

    private async Task<(bool Sent, QuickActionState? State)> SendQuickActionAsync(QuickActionDefinition action,
        int? percentage, CancellationToken cancellationToken, (string Operation, bool HasSeparateCloseAction)? cover = null)
    {
        var connection = QuickActionConnectionOrThrow();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var ct = linked.Token;
        // Opening a second popup can enqueue a write before the previous one finishes.
        await _quickActionGate.WaitAsync(ct);
        try
        {
            EnsureQuickActionConnection();
            using var client = new HaClient(connection.Server, connection.AccessToken);
            if (cover is { } selected)
            {
                var state = await ReadCoverStateAsync(client, action.EntityId, ct);
                EnsureQuickActionConnection();
                var operation = QuickActionPolicy.ResolveCameraCoverOperation(action, state, selected.HasSeparateCloseAction);
                if (operation != selected.Operation) return (false, state);
                action = action with { Operation = selected.Operation };
            }
            await client.InvokeQuickActionAsync(action, ct, percentage);
            return (true, null);
        }
        finally { _quickActionGate.Release(); }

        void EnsureQuickActionConnection()
        {
            ct.ThrowIfCancellationRequested();
            if (!IsQuickActionConnectionCurrent(connection))
                throw new InvalidOperationException("Home Assistant is not connected.");
        }
    }

    private static async Task<QuickActionState?> ReadCoverStateAsync(HaClient client, string entityId, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        return await client.GetCoverStateAsync(entityId, deadline.Token);
    }

    private bool IsQuickActionConnectionCurrent(QuickActionConnection connection) =>
        Connected && ReferenceEquals(connection, Volatile.Read(ref _quickActionConnection));

    private QuickActionConnection QuickActionConnectionOrThrow() =>
        Volatile.Read(ref _quickActionConnection) ??
        throw new InvalidOperationException("Connect to Home Assistant first.");

    public async Task SaveQuickActionAsync(QuickActionDefinition action, int? index)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            var actions = _settings.QuickActions.ToList();
            if (action.CameraEntityId is { } camera && !actions.Any(tile => tile.Operation == QuickActionPolicy.ViewCamera && tile.EntityId == camera))
                throw new InvalidOperationException("Add the camera tile before configuring its actions.");
            if (index is { } position)
            {
                if (position < 0 || position >= actions.Count) throw new ArgumentOutOfRangeException(nameof(index));
                var original = actions[position];
                if (original.Operation == QuickActionPolicy.ViewCamera &&
                    (action.Operation != original.Operation || action.EntityId != original.EntityId) &&
                    actions.Any(item => item.CameraEntityId == original.EntityId))
                    throw new InvalidOperationException("Remove this camera’s actions before changing its entity.");
                actions[position] = action;
            }
            else actions.Add(action);
            SaveSettings(_settings with { QuickActions = QuickActionPolicy.ValidateCollection(actions).ToArray() });
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task RemoveQuickActionAsync(int index)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            var actions = _settings.QuickActions.ToList();
            if (index < 0 || index >= actions.Count) throw new ArgumentOutOfRangeException(nameof(index));
            var action = actions[index];
            actions.RemoveAt(index);
            if (action.Operation == QuickActionPolicy.ViewCamera)
                actions.RemoveAll(item => item.CameraEntityId == action.EntityId);
            SaveSettings(_settings with { QuickActions = actions });
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task MoveQuickActionAsync(int index, int direction)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            var actions = _settings.QuickActions.ToList();
            if (direction is not (-1 or 1) || index < 0 || index >= actions.Count)
                throw new ArgumentOutOfRangeException(nameof(index));
            var location = actions[index].CameraEntityId;
            for (var destination = index + direction; destination >= 0 && destination < actions.Count; destination += direction)
            {
                if (actions[destination].CameraEntityId != location) continue;
                (actions[index], actions[destination]) = (actions[destination], actions[index]);
                SaveSettings(_settings with { QuickActions = actions });
                break;
            }
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task SetNotificationsEnabledAsync(bool enabled)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            if (enabled && !IsRegistered) throw new InvalidOperationException("Connect to Home Assistant first.");
            if (enabled && !NotificationsSupported) throw new InvalidOperationException("Windows notifications are unavailable on this PC.");
            SaveSettings(_settings with { NotificationsEnabled = enabled });
            if (enabled) await _notifications.ConfigureAsync(_settings, _credentials, _lifetime.Token);
            else await _notifications.DisableNotificationsAsync(_settings, _credentials, _lifetime.Token);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task SetNotificationSoundAsync(bool sound)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            SaveSettings(_settings with { NotificationSound = sound });
            _notifications.UpdateOptions(_settings);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task SetNotificationsOnlyWhenActiveAsync(bool enabled)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            SaveSettings(_settings with { NotificationsOnlyWhenActive = enabled });
            if (enabled) StartDisplayMonitor();
            else if (!_settings.ShareSensors || !_settings.EnabledSensors.Contains("display_state")) _display.Reset();
            _notifications.UpdateOptions(_settings);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public bool IsUserActive()
    {
        var displayState = _display.State;
        if (displayState == "off") return false;
        try
        {
            return NotificationPresence.IsActive(displayState, WindowsSensors.SessionLocked(), WindowsSensors.IdleSeconds());
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidDataException) { return false; }
    }

    private void StartDisplayMonitor()
    {
        try { _display.Start(); }
        catch (Win32Exception ex) { AppLog.Write("Monitor display for notifications", ex); }
    }

    public async Task SetCameraPopupsEnabledAsync(bool enabled)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            SaveSettings(_settings with { CameraPopupsEnabled = enabled });
            _notifications.UpdateOptions(_settings);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task SetPcControlEnabledAsync(bool enabled)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            if (enabled && !IsRegistered) throw new InvalidOperationException("Connect to Home Assistant first.");
            SaveSettings(_settings with { PcControlEnabled = enabled });
            await _notifications.ConfigureAsync(_settings, _credentials, _lifetime.Token);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task SetPcCommandEnabledAsync(string id, bool enabled)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            if (!PcCommandIds.IsKnown(id))
                throw new ArgumentOutOfRangeException(nameof(id));
            var commands = new HashSet<string>(_settings.EnabledPcCommands);
            if (enabled) commands.Add(id); else commands.Remove(id);
            SaveSettings(_settings with { EnabledPcCommands = commands });
            _notifications.UpdateOptions(_settings);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task SaveCustomCommandAsync(CustomCommandDefinition command)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            var validated = CustomCommandPolicy.Create(command.Id, command.Name, command.ExecutablePath,
                command.Arguments, command.Enabled, requireExecutable: true);
            var commands = _settings.CustomCommands.ToList();
            var index = commands.FindIndex(existing => existing.Id == validated.Id);
            if (index >= 0) commands[index] = validated;
            else
            {
                if (commands.Count >= CustomCommandPolicy.MaximumCommands)
                    throw new InvalidOperationException($"No more than {CustomCommandPolicy.MaximumCommands} custom commands can be configured.");
                commands.Add(validated);
            }
            CustomCommandPolicy.ValidateCollection(commands);
            SaveSettings(_settings with { CustomCommands = commands });
            _notifications.UpdateOptions(_settings);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task SetCustomCommandEnabledAsync(string id, bool enabled)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            var commands = _settings.CustomCommands.ToList();
            var index = commands.FindIndex(command => command.Id == id);
            if (index < 0) throw new ArgumentOutOfRangeException(nameof(id));
            commands[index] = commands[index] with { Enabled = enabled };
            SaveSettings(_settings with { CustomCommands = commands });
            _notifications.UpdateOptions(_settings);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task RemoveCustomCommandAsync(string id)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            var commands = _settings.CustomCommands.Where(command => command.Id != id).ToList();
            if (commands.Count == _settings.CustomCommands.Count) throw new ArgumentOutOfRangeException(nameof(id));
            SaveSettings(_settings with { CustomCommands = commands });
            _notifications.UpdateOptions(_settings);
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    public async Task TestCustomCommandAsync(CustomCommandDefinition command)
    {
        await _gate.WaitAsync(_lifetime.Token);
        try
        {
            var validated = CustomCommandPolicy.Create(command.Id, command.Name, command.ExecutablePath,
                command.Arguments, command.Enabled, requireExecutable: true);
            _notifications.TestCustomCommand(validated);
        }
        finally { _gate.Release(); }
    }

    public async Task TestNotificationAsync()
    {
        await _gate.WaitAsync(_lifetime.Token);
        try { await _notifications.TestAsync(_settings); }
        finally { _gate.Release(); }
    }

    private async Task StartMessageReceiverAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(500, ct);
            await _gate.WaitAsync(ct);
            try { await _notifications.ConfigureAsync(_settings, _credentials, ct); }
            finally { _gate.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { AppLog.Write("Notification startup", ex); }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        // Let the window subscribe before the first connection result is published.
        await Task.Delay(500, ct);
        int failures = 0;
        while (!ct.IsCancellationRequested)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            await _gate.WaitAsync(ct);
            try
            {
                if (_client is { } client && !_suspended && _credentials?.WebhookId is { } webhook)
                {
                    _reportStop = stop;
                    var snapshot = _settings;
                    var supported = AvailableSensors();
                    SensorReport report;
                    // Keep the lock for local state changes only. Reacquire it even
                    // after cancellation so late failures cannot change a new session.
                    _gate.Release();
                    try { report = await ReportAsync(client, webhook, snapshot, supported, stop.Token); }
                    finally { await _gate.WaitAsync(); }

                    if (!stop.IsCancellationRequested) ApplyReport(report);
                }
                failures = 0;
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                // A new pairing or sensor choice supersedes both results and errors.
                if (ct.IsCancellationRequested) break;
                failures = 0;
            }
            catch (RegistrationRemovedException)
            {
                _suspended = true;
                SetStatus(SessionState.DeviceRemoved, "The device was removed in Home Assistant. Its sensors will not be recreated automatically.", false);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                _suspended = true;
                SetStatus(SessionState.SignInRequired, "Update the access token in Settings.", false);
            }
            catch (Exception ex)
            {
                failures = Math.Min(failures + 1, 4);
                AppLog.Write("Sensor connection", ex);
                SetStatus(SessionState.Reconnecting, "Home Assistant is unavailable. HASS Connect will retry automatically.", false);
            }
            finally
            {
                _reportStop = null;
                _gate.Release();
            }
            await _publishRequested.WaitAsync(TimeSpan.FromSeconds(failures == 0 ? 15 : Math.Min(60, 5 * (1 << failures))), ct);
        }
    }

    private sealed record SensorReport(IReadOnlySet<string> Enabled, Dictionary<string, bool> Pending, SensorReading[] Readings);

    private async Task<SensorReport> ReportAsync(HaClient client, string webhook, Settings settings,
        IReadOnlyList<SensorDefinition> supported, CancellationToken ct)
    {
        var pending = new Dictionary<string, bool>(settings.PendingSensorChanges, StringComparer.Ordinal);
        if (settings.ShareSensors && pending.Count > 0)
        {
            foreach (var sensor in supported.Where(sensor => pending.ContainsKey(sensor.Id)))
            {
                // Apply explicit local intent before accepting later HA-side changes.
                await client.RegisterSensorAsync(webhook, sensor,
                    sensor.Type == "binary_sensor" ? null : "unknown", pending[sensor.Id], ct);
                pending.Remove(sensor.Id);
            }
        }
        var configuration = await client.WebhookAsync(webhook, "get_config", new { }, ct);
        ct.ThrowIfCancellationRequested();
        var plan = SensorSyncPlan.Create(settings, supported, ReadRemoteChoices(configuration));

        // Sample once per cycle, so registration and state updates use the same reading.
        if (plan.SensorsToRead.Any(sensor => NetworkSensors.Supports(sensor.Id)))
            await NetworkSensors.ConfigureTargetAsync(ServerAddress.Parse(settings.ServerUrl).Host, ct);
        ct.ThrowIfCancellationRequested();
        var readings = plan.SensorsToRead.Select(ReadSensor).ToArray();
        for (var index = 0; index < readings.Length; index++)
        {
            var sensor = plan.SensorsToRead[index];
            if (plan.SensorsToRegister.Contains(sensor.Id))
                await client.RegisterSensorAsync(webhook, sensor, readings[index].Value, true, ct);
        }
        if (readings.Length > 0)
        {
            var definitions = supported.ToDictionary(sensor => sensor.Id, StringComparer.Ordinal);
            var results = await client.UpdateSensorsAsync(webhook, readings, definitions, ct);
            foreach (var reading in readings)
            {
                if (results.ValueKind != JsonValueKind.Object ||
                    !results.TryGetProperty(reading.Id, out var result) || result.ValueKind != JsonValueKind.Object ||
                    !result.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True)
                    throw new InvalidDataException("Home Assistant rejected a sensor update.");
            }
        }
        return new(plan.EnabledIds, pending, readings);
    }

    private void ApplyReport(SensorReport report)
    {
        if (!report.Enabled.SetEquals(_settings.EnabledSensors) || report.Pending.Count != _settings.PendingSensorChanges.Count)
        {
            var disabled = _settings.EnabledSensors.Except(report.Enabled).ToArray();
            SaveSettings(_settings with { EnabledSensors = new(report.Enabled), PendingSensorChanges = report.Pending });
            foreach (var id in disabled) ResetSensor(id);
        }
        foreach (var id in _values.Keys.Where(id => !report.Enabled.Contains(id)).ToArray())
            _values.Remove(id);
        if (Paused)
        {
            SetStatus(SessionState.Paused, "Sensors are off. Home Assistant retains the last reported values.", true);
            return;
        }
        if (report.Readings.Length > 0)
        {
            foreach (var reading in report.Readings) _values[reading.Id] = reading.Value;
            LastReported = DateTimeOffset.Now;
        }
        SetStatus(SessionState.Connected, report.Enabled.Count == 0 ? "Choose which sensors this PC shares with Home Assistant." : "Enabled sensors report every 15 seconds.", true);
    }

    private SensorReading ReadSensor(SensorDefinition sensor)
    {
        var id = sensor.Id;
        try
        {
            var reading = id switch
            {
                "display_state" => new SensorReading(id, _display.Read()),
                "last_seen" => new SensorReading(id, DateTimeOffset.UtcNow.ToString("O")),
                _ => WindowsSensors.Read(id)
            };
            _sensorErrors.Remove(id);
            return reading;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidDataException or COMException)
        {
            // One unavailable Windows metric must not stop unrelated sensors or
            // make a healthy Home Assistant connection appear disconnected.
            if (_sensorErrors.Add(id)) AppLog.Write($"Read sensor {id}", ex);
            ResetSensor(id);
            return new(id, sensor.Type == "binary_sensor" ? null : "unknown");
        }
    }

    private static Dictionary<string, bool> ReadRemoteChoices(JsonElement configuration)
    {
        var choices = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (!configuration.TryGetProperty("entities", out var entities) || entities.ValueKind != JsonValueKind.Object)
            return choices;
        foreach (var entity in entities.EnumerateObject())
        {
            if (entity.Value.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Home Assistant returned an invalid sensor configuration.");
            choices[entity.Name] = !entity.Value.TryGetProperty("disabled", out var disabled) || disabled.ValueKind == JsonValueKind.False;
        }
        return choices;
    }

    private void SaveSettings(Settings settings)
    {
        _store.Save(settings);
        _settings = settings;
    }

    private IReadOnlyList<SensorDefinition> AvailableSensors() => WindowsSensors.AvailableFor(_settings);

    private void ResetSensor(string id)
    {
        if (id != "display_state") WindowsSensors.Reset(id);
        else if (!_settings.NotificationsOnlyWhenActive) _display.Reset();
    }

    private void SetStatus(SessionState state, string detail, bool connected)
    {
        State = state; Detail = detail; Connected = connected;
        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelAsync();
        try { await _loop; } catch (OperationCanceledException) { }
        await _messageReceiverStartup;
        // Wait for UI actions to finish before releasing connection resources.
        await _gate.WaitAsync();
        try
        {
            await _notifications.DisposeAsync();
            _display.Dispose();
            _client?.Dispose();
            _lifetime.Dispose();
        }
        finally { _gate.Release(); }
    }
}
