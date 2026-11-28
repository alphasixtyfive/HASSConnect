using HassConnect.Core;
using HassConnect.HomeAssistant;

namespace HassConnect.App.Views;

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

    public static (string Title, string? Artist)? NowPlaying(MediaPlayerState? player)
    {
        if (player is not { State: "playing", DisplayTitle: { } title }) return null;
        var artist = !string.IsNullOrWhiteSpace(player.Title) && !string.IsNullOrWhiteSpace(player.Artist) &&
            !title.Equals(player.Artist, StringComparison.OrdinalIgnoreCase) ? player.Artist : null;
        return (title, artist);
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
