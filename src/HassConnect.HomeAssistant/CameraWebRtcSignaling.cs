using System.Text.Json;
using System.Threading.Channels;

namespace HassConnect.HomeAssistant;

public sealed class CameraWebRtcSignaling : IAsyncDisposable
{
    private const int OfferId = 3;
    private readonly HaWebSocket _socket;
    private readonly string _entityId;

    internal CameraWebRtcSignaling(HaWebSocket socket, string entityId, JsonElement configuration)
    {
        _socket = socket;
        _entityId = entityId;
        Configuration = configuration;
    }

    public JsonElement Configuration { get; }

    public async Task RunAsync(string offer, ChannelReader<JsonElement> candidates,
        Action<JsonElement> receiveSignal, CancellationToken ct)
    {
        await _socket.SendAsync(new { id = OfferId, type = "camera/webrtc/offer", entity_id = _entityId, offer }, ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var session = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var receive = ReceiveSignalsAsync(session, receiveSignal, stop.Token);
        var send = SendCandidatesAsync(session.Task, candidates, stop.Token);
        try { await await Task.WhenAny(receive, send); }
        finally
        {
            await stop.CancelAsync();
            try { await Task.WhenAll(receive, send); }
            catch when (stop.IsCancellationRequested) { }
        }
    }

    private async Task ReceiveSignalsAsync(TaskCompletionSource<string> session, Action<JsonElement> receiveSignal,
        CancellationToken ct)
    {
        while (true)
        {
            var message = await _socket.ReadAsync(ct);
            if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.Number) continue;

            if (HaWebSocket.MessageType(message) == "result")
            {
                HaWebSocket.EnsureSuccess(message);
                continue;
            }
            if (!id.TryGetInt32(out var value) || value != OfferId || HaWebSocket.MessageType(message) != "event" ||
                !message.TryGetProperty("event", out var signal)) continue;

            switch (HaWebSocket.MessageType(signal))
            {
                case "session" when signal.TryGetProperty("session_id", out var sessionId) &&
                    sessionId.ValueKind == JsonValueKind.String && sessionId.GetString() is { Length: > 0 } name:
                    session.TrySetResult(name);
                    break;
                case "answer" or "candidate":
                    receiveSignal(signal);
                    break;
                case "error":
                    throw new InvalidDataException("Home Assistant could not start WebRTC.");
            }
        }
    }

    private async Task SendCandidatesAsync(Task<string> session, ChannelReader<JsonElement> candidates, CancellationToken ct)
    {
        var sessionId = await session.WaitAsync(ct);
        var id = OfferId;
        await foreach (var candidate in candidates.ReadAllAsync(ct))
            await _socket.SendAsync(new { id = ++id, type = "camera/webrtc/candidate", entity_id = _entityId,
                session_id = sessionId, candidate }, ct);
    }

    public ValueTask DisposeAsync() => _socket.DisposeAsync();
}
