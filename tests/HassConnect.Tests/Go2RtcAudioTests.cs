using System.Net;
using System.Net.Sockets;
using System.Text;
using HassConnect.HomeAssistant;

namespace HassConnect.Tests;

public sealed class Go2RtcAudioTests
{
    [Fact]
    public async Task ReadsAudioAcrossAnInterleavedKeepAliveResponse()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = deadline.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serve = ServeAudioAsync(listener, ct);

        using var audio = await Go2RtcAudio.ConnectAsync(new Uri("http://127.0.0.1"), "camera.test",
            talkback: false, ((IPEndPoint)listener.LocalEndpoint).Port, ct);
        Assert.Equal(new byte[] { 0x11, 0x22 }, (await audio.ReadAudioAsync(ct)).ToArray());
        await audio.SendKeepAliveAsync(ct);
        Assert.Equal(new byte[] { 0x33, 0x44 }, (await audio.ReadAudioAsync(ct)).ToArray());
        await serve;
    }

    private static async Task ServeAudioAsync(TcpListener listener, CancellationToken ct)
    {
        using var client = await listener.AcceptTcpClientAsync(ct);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        const string description = "v=0\r\nm=audio 0 RTP/AVP 96\r\na=rtpmap:96 PCMU/8000\r\n" +
            "a=recvonly\r\na=control:trackID=0\r\n";
        await RespondAsync("DESCRIBE", 1, $"Content-Length: {description.Length}\r\n", description);
        await RespondAsync("SETUP", 2, "Session: safetest;timeout=60\r\n");
        await RespondAsync("PLAY", 3, "Session: safetest\r\n");
        await SendFrameAsync(0x11, 0x22);
        await RespondAsync("OPTIONS", 4, "Content-Length: 2\r\n", "OK");
        await SendFrameAsync(0x33, 0x44);

        async Task RespondAsync(string method, int sequence, string headers, string body = "")
        {
            var request = await reader.ReadLineAsync(ct);
            Assert.StartsWith(method + " ", request);
            var requestHeaders = new List<string>();
            while (await reader.ReadLineAsync(ct) is { Length: > 0 } line) requestHeaders.Add(line);
            Assert.Contains($"CSeq: {sequence}", requestHeaders);
            if (sequence >= 3) Assert.Contains("Session: safetest", requestHeaders);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"RTSP/1.0 200 OK\r\nCSeq: {sequence}\r\n{headers}\r\n{body}"), ct);
        }

        Task SendFrameAsync(byte first, byte second) =>
            stream.WriteAsync(new byte[] { (byte)'$', 0, 0, 14, 0x80, 96, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, first, second }, ct).AsTask();
    }

    [Fact]
    public void SelectsSeparateReceiveAndTalkTracks()
    {
        const string description = """
            v=0
            m=audio 0 RTP/AVP 96
            a=rtpmap:96 PCMU/8000
            a=recvonly
            a=control:trackID=0
            m=audio 0 RTP/AVP 0
            a=rtpmap:0 PCMU/8000
            a=sendonly
            a=control:trackID=1
            """;

        Assert.Equal(("trackID=0", (byte)96), Go2RtcAudio.FindTrack(description, "recvonly"));
        Assert.Equal(("trackID=1", (byte)0), Go2RtcAudio.FindTrack(description, "sendonly"));
    }

    [Fact]
    public void RejectsAnAudioControlThatCanChangeTheConnectionTarget()
    {
        const string description = """
            v=0
            m=audio 0 RTP/AVP 0
            a=rtpmap:0 PCMU/8000
            a=sendonly
            a=control:rtsp://another.example/trackID=1
            """;
        Assert.Throws<InvalidDataException>(() => Go2RtcAudio.FindTrack(description, "sendonly"));
    }

    [Theory]
    [InlineData("192.168.1.21", true)]
    [InlineData("172.31.15.20", true)]
    [InlineData("172.32.15.20", false)]
    [InlineData("203.0.113.1", false)]
    [InlineData("fd12:3456::1", true)]
    public void LimitsUnencryptedAudioToLocalAddresses(string address, bool local) =>
        Assert.Equal(local, Go2RtcAudio.IsLocalAddress(IPAddress.Parse(address)));
}
