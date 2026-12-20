using HassConnect.Core;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

namespace HassConnect.App.Views;

public sealed record QuickIconChoice(string Id, string Name, string? Glyph, string Category, string? Path = null)
{
    public IconElement Icon => new IconSourceElement { IconSource = CreateSource(20), Width = 20, Height = 20 };
    public override string ToString() => Name;

    public IconSource CreateSource(double size)
    {
        if (Path is null) return QuickActionIcons.FontSource(Glyph!, size);
        var geometry = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), $"F1 {Path}");
        var scale = size / 24;
        geometry.Transform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
        return new PathIconSource { Data = geometry };
    }
}

internal static partial class QuickActionIcons
{
    // Use Segoe Fluent Icons where available. The mdi: IDs keep saved quick
    // actions compatible with Home Assistant icon settings.
    public static IReadOnlyList<QuickIconChoice> Choices { get; } = Array.AsReadOnly<QuickIconChoice>([
        new("mdi:home", "Home", "\uE80F", "Home"),
        new("mdi:map-marker", "Location", "\uE707", "Home"),
        new("mdi:car", "Car", "\uE804", "Home"),
        new("mdi:lock", "Lock", "\uE72E", "Home"),
        new("mdi:lock-open", "Unlock", "\uE785", "Home"),
        new("mdi:window-open", "Panel", "\uE8A0", "Home"),
        new("mdi:earth", "World", "\uE909", "Home"),
        new("mdi:calendar", "Calendar", "\uE787", "Home"),
        new("mdi:cloud", "Cloud", "\uE753", "Home"),
        new("mdi:weather-sunny", "Day", "\uE793", "Home"),
        new("mdi:weather-night", "Night", "\uE708", "Home"),
        new("mdi:bell-outline", "Bell", "\uF2A3", "Home"),
        new("mdi:shield-outline", "Security", "\uEA18", "Home"),
        new("mdi:account-group", "People", "\uE716", "Home"),
        new("mdi:cart", "Shopping", "\uE7BF", "Home"),

        new("mdi:lightbulb", "Light", "\uEA80", "Lighting"),
        new("mdi:brightness-6", "Brightness", "\uE706", "Lighting"),

        new("mdi:power", "Power", "\uE7E8", "Devices"),
        new("mdi:toggle-switch", "Switch", "\uF19F", "Devices"),
        new("mdi:lightning-bolt-outline", "Energy", "\uE945", "Devices"),
        new("mdi:battery-charging", "Charging", "\uE85B", "Devices"),
        new("mdi:desktop-classic", "Desktop PC", "\uE977", "Devices"),
        new("mdi:webcam", "Webcam", "\uE8B8", "Devices"),
        new("mdi:gesture-tap-button", "Tap", "\uE8B0", "Devices"),
        new("mdi:wifi", "Wi-Fi", "\uE701", "Devices"),
        new("mdi:bluetooth", "Bluetooth", "\uE702", "Devices"),
        new("mdi:phone", "Phone", "\uE717", "Devices"),
        new("mdi:camera", "Camera", "\uE722", "Devices"),
        new("mdi:television", "TV", "\uE7F4", "Devices"),
        new("mdi:speaker", "Speakers", "\uE7F5", "Devices"),
        new("mdi:headphones", "Headphones", "\uE7F6", "Devices"),
        new("mdi:gamepad", "Game", "\uE7FC", "Devices"),
        new("mdi:printer", "Printer", "\uE749", "Devices"),
        new("mdi:tablet", "Tablet", "\uE70A", "Devices"),
        new("mdi:flashlight", "Flashlight", "\uE754", "Devices"),
        new("mdi:laptop", "Laptop", "\uE7F8", "Devices"),
        new("mdi:microphone", "Microphone", "\uE720", "Devices"),

        new("mdi:play", "Play", "\uE768", "Media"),
        new("mdi:pause", "Pause", "\uE769", "Media"),
        new("mdi:stop", "Stop", "\uE71A", "Media"),
        new("mdi:volume-high", "Volume", "\uE767", "Media"),
        new("mdi:volume-off", "Mute", "\uE74F", "Media"),
        new("mdi:video", "Video", "\uE714", "Media"),
        new("mdi:music", "Audio", "\uE8D6", "Media"),
        new("mdi:movie-open", "Movies", "\uE8B2", "Media"),
        new("mdi:music-note", "Music", "\uEC4F", "Media"),
        new("mdi:album", "Album", "\uE93C", "Media"),
        new("mdi:equalizer", "Equalizer", "\uE9E9", "Media"),
        new("mdi:projector", "Projector", "\uE95D", "Media"),
        new("mdi:gamepad-variant-outline", "Console", "\uE967", "Media"),

        new("mdi:star", "Star", "\uE734", "Symbols"),
        new("mdi:heart-outline", "Heart", "\uEB51", "Symbols"),
        new("mdi:flag", "Flag", "\uE7C1", "Symbols"),
        new("mdi:check", "Check", "\uE73E", "Symbols"),
        new("mdi:alert", "Warning", "\uE7BA", "Symbols"),
        new("mdi:cog", "Settings", "\uE713", "Symbols"),
        new("mdi:clock-outline", "Clock", "\uE917", "Symbols"),
        new("mdi:magnify", "Search", "\uE721", "Symbols"),
        new("mdi:plus", "Add", "\uE710", "Symbols"),
        new("mdi:pencil", "Edit", "\uE70F", "Symbols"),
        new("mdi:pin", "Pin", "\uE718", "Symbols"),
        new("mdi:file-document-outline", "Document", "\uE8A5", "Symbols"),
        new("mdi:refresh", "Refresh", "\uE72C", "Symbols"),
        new("mdi:palette", "Color", "\uE790", "Symbols"),

        // Custom outlines on the same 24 unit grid as the other paths.
        new("mdi:light-recessed", "Ceiling spot", null, "Lighting",
            Path: "M2 8A10 4 0 1 1 22 8A10 4 0 1 1 2 8Z " +
                  "M3.7 8A8.3 2.3 0 1 0 20.3 8A8.3 2.3 0 1 0 3.7 8Z " +
                  "M6.4 13.4L7.8 14.2L5.3 18.5L3.9 17.7Z M11.2 14.4H12.8V20H11.2Z " +
                  "M16.2 14.2L17.6 13.4L20.1 17.7L18.7 18.5Z"),
        new("mdi:doorbell-video", "Intercom", null, "Home",
            Path: "M5 2H13Q16 2 16 5V19Q16 22 13 22H5Q2 22 2 19V5Q2 2 5 2Z " +
                  "M5 3.6Q3.6 3.6 3.6 5V19Q3.6 20.4 5 20.4H13Q14.4 20.4 14.4 19V5Q14.4 3.6 13 3.6Z " +
                  "M6 6H12V7.5H6Z M6 9H12V10.5H6Z " +
                  "M6 15.5A3 3 0 1 1 12 15.5A3 3 0 1 1 6 15.5Z M7.5 15.5A1.5 1.5 0 1 0 10.5 15.5A1.5 1.5 0 1 0 7.5 15.5Z " +
                  "M18.4 6Q20.8 9.5 18.4 13L17.1 12.1Q18.8 9.5 17.1 6.9Z " +
                  "M21 4Q24.6 9.5 21 15L19.7 14.1Q22.7 9.5 19.7 4.9Z"),
        .. MaterialDesignChoices()
    ]);

    private static readonly IReadOnlyDictionary<string, QuickIconChoice> IconsById =
        Choices.ToDictionary(choice => choice.Id, StringComparer.Ordinal);

    public static QuickIconChoice? Find(string icon) =>
        IconsById.GetValueOrDefault(icon) ?? IconsById.GetValueOrDefault($"{icon}-outline");

    public static IconSource SourceFor(string? icon, string entityId, double size)
    {
        var selected = string.IsNullOrWhiteSpace(icon) ? QuickActionPolicy.DefaultIcon(entityId) : icon;
        return Find(selected)?.CreateSource(size) ?? FontSource(FallbackGlyph(selected, entityId), size);
    }

    private static string FallbackGlyph(string selected, string entityId) => selected switch
    {
        "mdi:button-pointer" => "\uE8B0",
        "mdi:home-assistant" => "\uE80F",
        "mdi:check-circle-outline" => "\uE73A",
        "mdi:script-text" => "\uE8A5",
        _ => GlyphForDomain(entityId)
    };

    internal static FontIconSource FontSource(string glyph, double size) => new()
    {
        Glyph = glyph,
        FontSize = size,
        FontFamily = new FontFamily("Segoe Fluent Icons")
    };

    private static string GlyphForDomain(string entityId) => entityId.Split('.')[0] switch
    {
        "light" => "\uEA80",
        "switch" => "\uE7E8",
        "input_boolean" => "\uE73A",
        "fan" => "\uE72C",
        "cover" => "\uE8A0",
        "camera" => "\uE722",
        "media_player" => "\uE7F5",
        "scene" => "\uE790",
        "script" => "\uE8A5",
        "button" => "\uE8B0",
        _ => "\uE7C3"
    };
}
