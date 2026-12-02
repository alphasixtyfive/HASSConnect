using System.Text.RegularExpressions;

namespace HassConnect.HomeAssistant;

public static partial class CameraHlsRequest
{
    public static bool IsMediaRequest(Uri manifest, Uri request)
    {
        if (request.Scheme != manifest.Scheme || request.Host != manifest.Host || request.Port != manifest.Port ||
            request.UserInfo.Length != 0) return false;
        var directory = manifest.AbsolutePath[..(manifest.AbsolutePath.LastIndexOf('/') + 1)];
        var path = request.AbsolutePath;
        return path.StartsWith(directory, StringComparison.Ordinal) && MediaPath().IsMatch(path[directory.Length..]);
    }

    [GeneratedRegex(@"\A(?:[a-zA-Z0-9_-]+/)*[a-zA-Z0-9_-]+(?:\.[a-zA-Z0-9_-]+)*\.(?:m3u8|mp4|m4s|ts|aac)\z", RegexOptions.CultureInvariant)]
    private static partial Regex MediaPath();
}
