using System.Net;
using HassConnect.Core;

namespace HassConnect.HomeAssistant;

public sealed partial class HaClient
{
    public async Task<byte[]> DownloadMediaArtworkAsync(string artwork, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(7));
        var token = deadline.Token;
        var server = _http.BaseAddress!;
        if (!Uri.TryCreate(server, artwork, out var address) || !CanLoadArtwork(server, address))
            throw new InvalidDataException("The media artwork URL is unsupported.");

        for (var redirects = 0; ; redirects++)
        {
            using var request = ServerAddress.SameOrigin(server, address)
                ? Authorized(HttpMethod.Get, address.AbsoluteUri) : new HttpRequestMessage(HttpMethod.Get, address);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (redirects >= 2 || response.Headers.Location is not { } location ||
                    !Uri.TryCreate(address, location, out var next) || !CanLoadArtwork(server, next) ||
                    address.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidDataException("The media artwork redirect is unsupported.");
                address = next;
                continue;
            }

            response.EnsureSuccessStatusCode();
            var bytes = await NotificationImageClient.ReadImageBytesAsync(response, token).ConfigureAwait(false);
            if (!NotificationImageClient.IsSupportedImage(bytes) && !IsWebp(bytes))
                throw new InvalidDataException("Home Assistant did not return supported media artwork.");
            return bytes;
        }
    }

    private static bool CanLoadArtwork(Uri server, Uri address) =>
        string.IsNullOrEmpty(address.UserInfo) &&
        (address.Scheme == Uri.UriSchemeHttps ||
         (address.Scheme == Uri.UriSchemeHttp && server.Scheme == Uri.UriSchemeHttp &&
          string.Equals(server.IdnHost, address.IdnHost, StringComparison.OrdinalIgnoreCase)));

    private static bool IsWebp(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8);
}
