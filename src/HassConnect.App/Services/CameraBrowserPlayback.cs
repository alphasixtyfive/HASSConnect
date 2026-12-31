using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using HassConnect.HomeAssistant;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace HassConnect.App.Services;

internal sealed class CameraBrowserPlayback(Border host) : IDisposable
{
    private static readonly Lazy<string> PlayerPage = new(ReadPlayerPage);
    private static readonly Lazy<byte[]> HlsScript = new(() => ReadAsset("HassConnect.hls.js"));
    private static Task<CoreWebView2Environment>? s_environment;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly List<string> _startup = [];
    private readonly TaskCompletionSource _pageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> _offer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> _failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Channel<JsonElement> _candidates = Channel.CreateBounded<JsonElement>(64);
    private WebView2? _view;
    private CoreWebView2? _core;
    private string _phase = "Home Assistant camera capabilities";
    private bool _muted = true;

    public Task PlayWebRtcAsync(Func<CancellationToken, Task<CameraWebRtcSignaling?>> connect, Action live, CancellationToken ct) =>
        PlayAsync(token => RunWebRtcAsync(connect, token), "WebRTC", TimeSpan.FromSeconds(8), live, ct);

    public Task PlayHlsAsync(Uri manifest, Action live, CancellationToken ct) =>
        PlayAsync(token => RunHlsAsync(manifest, token), "LL-HLS", TimeSpan.FromSeconds(10), live, ct);

    private async Task PlayAsync(Func<CancellationToken, Task> run, string transport, TimeSpan startupTimeout,
        Action live, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var stream = run(stop.Token);
        try
        {
            Task first;
            try { first = await Task.WhenAny(stream, _failed.Task, _firstFrame.Task).WaitAsync(startupTimeout, ct); }
            catch (TimeoutException) { throw new TimeoutException($"Timed out waiting for {_phase}. {string.Join(", ", _startup)}"); }
            if (first == _failed.Task) throw new IOException(await _failed.Task);
            await first;
            if (first == stream) return;

            ct.ThrowIfCancellationRequested();
            AppLog.Write($"Camera {transport} timing", string.Join(", ", _startup));
            live();

            var ended = await Task.WhenAny(stream, _failed.Task).WaitAsync(ct);
            if (ended == _failed.Task) throw new IOException(await _failed.Task);
            await ended;
        }
        finally
        {
            await stop.CancelAsync();
            try { await stream; }
            catch when (stop.IsCancellationRequested) { }
        }
    }

    private async Task RunWebRtcAsync(Func<CancellationToken, Task<CameraWebRtcSignaling?>> connect, CancellationToken ct)
    {
        await using var signaling = await connect(ct);
        ct.ThrowIfCancellationRequested();
        if (signaling is null) return;
        Mark("home_assistant");

        var core = await OpenPageAsync(null, ct);
        _phase = "the local offer";
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "start", config = signaling.Configuration }));

        var offer = await _offer.Task.WaitAsync(ct);
        ct.ThrowIfCancellationRequested();
        Mark("offer");
        _phase = "the remote answer";
        await signaling.RunAsync(offer, _candidates.Reader, signal =>
        {
            ct.ThrowIfCancellationRequested();
            if (signal.GetProperty("type").GetString() == "answer")
            {
                Mark("answer");
                _phase = "the media connection";
            }
            core.PostWebMessageAsJson(signal.GetRawText());
        }, ct);
    }

    private async Task RunHlsAsync(Uri manifest, CancellationToken ct)
    {
        var core = await OpenPageAsync(manifest, ct);
        _phase = "the first HLS frame";
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "hls", url = manifest.AbsoluteUri }));
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
    }

    private async Task<CoreWebView2> OpenPageAsync(Uri? manifest, CancellationToken ct)
    {
        _phase = "the WebView2 runtime";
        if (s_environment is null || s_environment.IsFaulted)
        {
            // The app unmutes the video from native controls. Without a gesture inside the page,
            // Chromium's default autoplay policy would pause it.
            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required"
            };
            s_environment = CoreWebView2Environment.CreateWithOptionsAsync(null,
                Path.Combine(UserDataDirectory.Path, "CameraBrowser"), options).AsTask();
        }
        var environment = await s_environment.WaitAsync(ct);
        ct.ThrowIfCancellationRequested();
        var view = _view = new CameraVideoView { IsTabStop = false };
        AutomationProperties.SetAccessibilityView(view, AccessibilityView.Raw);
        host.Child = view;
        _phase = "the browser control";
        await view.EnsureCoreWebView2Async(environment).AsTask(ct);
        ct.ThrowIfCancellationRequested();

        var core = _core = view.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        core.ProcessFailed += (_, args) => _failed.TrySetResult($"Browser process failed ({args.ProcessFailedKind}).");
        core.WebMessageReceived += ReceiveWebMessage;
        core.NavigationCompleted += (_, args) =>
        {
            if (!args.IsSuccess) _failed.TrySetResult($"Player page failed to load ({args.WebErrorStatus}).");
        };
        _phase = "the player page";
        var page = manifest is null ? null : ConfigureHlsPage(core, manifest);
        var openingPage = true;
        core.NavigationStarting += (_, args) =>
        {
            args.Cancel = !openingPage || page is not null && args.Uri != page.AbsoluteUri;
            openingPage = false;
        };
        if (page is null) core.NavigateToString(PlayerPage.Value);
        else core.Navigate(page.AbsoluteUri);
        await _pageReady.Task.WaitAsync(ct);
        ct.ThrowIfCancellationRequested();
        Mark("browser");
        return core;
    }

    private static Uri ConfigureHlsPage(CoreWebView2 core, Uri manifest)
    {
        // The synthetic page shares the stream origin, so the browser can fetch LL-HLS
        // playlists and parts directly without widening Home Assistant's CORS policy.
        const string scriptName = "_hass_connect_hls.js";
        var page = new Uri(manifest, "_hass_connect_player.html");
        var script = new Uri(manifest, scriptName);
        var html = Encoding.UTF8.GetBytes(PlayerPage.Value.Replace("<!-- HLS runtime -->",
            $"<script src=\"{scriptName}\"></script>", StringComparison.Ordinal));
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, args) =>
        {
            var request = args.Request;
            if (request.Method != "GET" || !Uri.TryCreate(request.Uri, UriKind.Absolute, out var uri))
            {
                args.Response = Block();
                return;
            }
            if (uri.Equals(page))
                args.Response = Serve(html, "text/html; charset=utf-8");
            else if (uri.Equals(script))
                args.Response = Serve(HlsScript.Value, "text/javascript");
            else if (!CameraHlsRequest.IsMediaRequest(manifest, uri))
                args.Response = Block();
            else if (uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
                request.Headers.SetHeader("Cache-Control", "no-cache, no-store");
        };
        return page;

        CoreWebView2WebResourceResponse Serve(byte[] content, string type) =>
            core.Environment.CreateWebResourceResponse(new MemoryStream(content, writable: false).AsRandomAccessStream(),
                200, "OK", $"Content-Type: {type}\r\nCache-Control: no-store");

        CoreWebView2WebResourceResponse Block() => core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
    }

    private void ReceiveWebMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (args.Source != sender.Source) return;
        using var doc = JsonDocument.Parse(args.WebMessageAsJson);
        var message = doc.RootElement;
        switch (message.GetProperty("type").GetString())
        {
            case "ready":
                _pageReady.TrySetResult();
                break;
            case "offer":
                _offer.TrySetResult(message.GetProperty("offer").GetString()!);
                break;
            case "candidate":
                if (!_candidates.Writer.TryWrite(message.GetProperty("candidate").Clone())) _failed.TrySetResult("Too many local ICE candidates.");
                break;
            case "connected":
                Mark("connected");
                _phase = "the first video frame";
                break;
            case "playing":
                Mark("frame");
                _firstFrame.TrySetResult();
                break;
            case "failed":
                _failed.TrySetResult(message.GetProperty("reason").GetString() ?? "Browser playback failed.");
                break;
        }
    }

    private void Mark(string stage) => _startup.Add($"{stage}={Stopwatch.GetElapsedTime(_started).TotalMilliseconds:F0}ms");

    public void SetMuted(bool muted)
    {
        if (_muted == muted) return;
        _muted = muted;
        if (!_firstFrame.Task.IsCompletedSuccessfully || _core is not { } core) return;
        try { core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "mute", muted })); }
        catch (COMException) { _failed.TrySetResult("The browser player stopped responding."); }
    }

    public void Dispose()
    {
        if (_view is not { } view) return;
        if (_core is { } core) core.WebMessageReceived -= ReceiveWebMessage;
        _core = null;
        _view = null;
        if (ReferenceEquals(host.Child, view)) host.Child = null;
        view.Close();
    }

    private static string ReadPlayerPage() => Encoding.UTF8.GetString(ReadAsset("HassConnect.CameraPlayer.html"));

    private static byte[] ReadAsset(string name)
    {
        using var resource = typeof(CameraBrowserPlayback).Assembly.GetManifestResourceStream(name)!;
        using var bytes = new MemoryStream();
        resource.CopyTo(bytes);
        return bytes.ToArray();
    }

    private sealed class CameraVideoView : WebView2
    {
        // Playback controls are native XAML siblings of the video surface.
        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
    }
}
