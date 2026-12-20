using HassConnect.Core;
using HassConnect.HomeAssistant;

namespace HassConnect.App.Views;

internal sealed record QuickPlayerDetails(string? Title, string? Artist, string? Volume);

internal static class QuickActionLabels
{
    public static string Status(QuickActionDefinition action, QuickActionState? reading) =>
        action.Operation is QuickActionPolicy.Run or QuickActionPolicy.ViewCamera
            ? Operation(action.Operation) : reading?.State switch
        {
            null => action.Operation == QuickActionPolicy.OpenMediaPlayer ? Operation(action.Operation) : "Status unavailable",
            "playing" => "Playing",
            "paused" => "Paused",
            "buffering" => "Buffering",
            "idle" => "Idle",
            "standby" => "Standby",
            "on" => "On",
            "off" => "Off",
            "open" => "Open",
            "closed" => "Closed",
            "opening" => "Opening",
            "closing" => "Closing",
            "unavailable" => "Unavailable",
            _ => "Unknown"
        };

    public static QuickPlayerDetails? PlayerDetails(MediaPlayerState? player)
    {
        if (player is not { State: "playing" or "paused" or "buffering" or "idle" or "on" }) return null;
        var title = player.State is "idle" or "on" ? null : player.DisplayTitle?.Trim();
        var artist = player.Artist?.Trim();
        if (title is null || string.IsNullOrWhiteSpace(player.Title) || string.IsNullOrEmpty(artist) ||
            title.Equals(artist, StringComparison.OrdinalIgnoreCase))
            artist = null;
        var volume = player.IsMuted == true ? "Muted" :
            player.Volume is { } level ? $"Volume {level * 100:F0}%" : null;
        return new(title, artist, volume);
    }

    public static string Operation(string operation) => operation switch
    {
        QuickActionPolicy.Toggle => "Toggle",
        QuickActionPolicy.TurnOn => "Turn on",
        QuickActionPolicy.TurnOff => "Turn off",
        QuickActionPolicy.Run => "Run",
        QuickActionPolicy.OpenCover => "Open",
        QuickActionPolicy.CloseCover => "Close",
        QuickActionPolicy.StopCover => "Stop",
        QuickActionPolicy.Brightness => "Brightness slider",
        QuickActionPolicy.Volume => "Volume slider",
        QuickActionPolicy.ViewCamera => "View live",
        QuickActionPolicy.OpenMediaPlayer => "Open player",
        _ => operation
    };
}
