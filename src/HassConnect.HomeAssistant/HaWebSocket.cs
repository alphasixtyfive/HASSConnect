using System.Net;
using System.Net.WebSockets;
using System.Text.Json;

namespace HassConnect.HomeAssistant;

internal sealed class HaWebSocket : IAsyncDisposable
{
    private const int MaximumMessageBytes = 128 * 1024;
    private readonly ClientWebSocket _socket;

    private HaWebSocket(ClientWebSocket socket) => _socket = socket;

    public static async Task<HaWebSocket> ConnectAsync(Uri server, string token, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);
        var connection = new HaWebSocket(socket);

        try
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshake.CancelAfter(TimeSpan.FromSeconds(20));
            await socket.ConnectAsync(WebSocketUri(server), handshake.Token);
            if (MessageType(await connection.ReadAsync(handshake.Token)) != "auth_required")
                throw new InvalidDataException("Unexpected Home Assistant handshake.");

            await connection.SendAsync(new { type = "auth", access_token = token }, handshake.Token);
            var result = MessageType(await connection.ReadAsync(handshake.Token));
            if (result == "auth_invalid")
                throw new HttpRequestException("Home Assistant rejected the access token.", null, HttpStatusCode.Unauthorized);
            if (result != "auth_ok")
                throw new InvalidDataException("Unexpected Home Assistant authentication response.");
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public Task SendAsync(object payload, CancellationToken ct) =>
        _socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(payload).AsMemory(), WebSocketMessageType.Text, true, ct).AsTask();

    public Task<JsonElement> ReadAsync(CancellationToken ct) => ReadAsync(ct, MaximumMessageBytes);

    private async Task<JsonElement> ReadAsync(CancellationToken ct, int maximumMessageBytes)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[4096];
        ValueWebSocketReceiveResult chunk;
        do
        {
            chunk = await _socket.ReceiveAsync(buffer.AsMemory(), ct);
            if (chunk.MessageType != WebSocketMessageType.Text)
                throw new WebSocketException("Home Assistant closed the connection.");
            if (bytes.Length + chunk.Count > maximumMessageBytes)
                throw new InvalidDataException("Home Assistant sent an unexpectedly large message.");
            bytes.Write(buffer, 0, chunk.Count);
        } while (!chunk.EndOfMessage);

        using var document = JsonDocument.Parse(bytes.ToArray());
        return document.RootElement.Clone();
    }

    public async Task<JsonElement> ReadResultAsync(int id, CancellationToken ct, bool registrationRequest = false,
        int maximumMessageBytes = MaximumMessageBytes, bool allowUnsupported = false)
    {
        while (true)
        {
            var message = await ReadAsync(ct, maximumMessageBytes);
            if (MessageType(message) != "result" || !message.TryGetProperty("id", out var messageId) ||
                messageId.ValueKind != JsonValueKind.Number || !messageId.TryGetInt32(out var resultId) || resultId != id)
                continue;
            EnsureSuccess(message, registrationRequest, allowUnsupported);
            return message.TryGetProperty("result", out var result) ? result : default;
        }
    }

    public static string? MessageType(JsonElement message) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty("type", out var type) &&
        type.ValueKind == JsonValueKind.String ? type.GetString() : null;

    internal static void EnsureSuccess(JsonElement message, bool registrationRequest = false, bool allowUnsupported = false)
    {
        if (message.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True) return;
        var code = message.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
            error.TryGetProperty("code", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (code is "unauthorized" or "auth_invalid")
            throw new HttpRequestException("Home Assistant rejected the access token.", null, HttpStatusCode.Unauthorized);
        if (code == "not_found" && registrationRequest) throw new RegistrationRemovedException();
        if (allowUnsupported && code is "not_supported" or "unknown_command")
            throw new NotSupportedException("Home Assistant does not support this request.");
        throw new InvalidDataException("Home Assistant rejected a WebSocket request.");
    }

    private static Uri WebSocketUri(Uri server) =>
        new UriBuilder(new Uri(server, "api/websocket")) { Scheme = server.Scheme == "https" ? "wss" : "ws" }.Uri;

    public async ValueTask DisposeAsync()
    {
        if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token); }
            catch (Exception exception) when (exception is WebSocketException or OperationCanceledException) { }
        }
        _socket.Dispose();
    }
}
