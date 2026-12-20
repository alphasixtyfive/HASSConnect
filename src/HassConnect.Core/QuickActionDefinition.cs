using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace HassConnect.Core;

[JsonConverter(typeof(JsonStringEnumConverter<QuickActionSize>))]
public enum QuickActionSize { Auto, Compact, Wide }

public sealed record QuickActionDefinition(string EntityId, string Label, string Icon, string Operation)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public QuickActionSize Size { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CameraEntityId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RequireConfirmation { get; init; }

    [JsonIgnore]
    public bool ShouldConfirm => CameraEntityId is not null &&
        (RequireConfirmation ?? QuickActionPolicy.DefaultConfirmation(EntityId));
}

public sealed record QuickActionEntity(string EntityId, string Name, string Icon, string State,
    int? SupportedFeatures = null, bool SupportsBrightness = false)
{
    public IReadOnlyList<string> Operations => QuickActionPolicy.AllowedOperations(EntityId, SupportedFeatures ?? 0, SupportsBrightness);
}

public sealed record QuickActionState(string State, int? Brightness = null, int? Volume = null)
{
    public int? SupportedFeatures { get; init; }
    public string? DeviceClass { get; init; }

    public int? LevelFor(string operation) => operation switch
    {
        QuickActionPolicy.Brightness => Brightness,
        QuickActionPolicy.Volume => Volume,
        _ => null
    };

    public static QuickActionState? Predict(QuickActionDefinition action, QuickActionState? current, int? percentage)
    {
        var state = current?.State;
        if (percentage is { } level)
        {
            return action.Operation switch
            {
                QuickActionPolicy.Brightness => new(level == 0 ? "off" : "on", Brightness: level),
                QuickActionPolicy.Volume => new(state ?? "on", Volume: level),
                _ => null
            };
        }

        var next = action.Operation switch
        {
            QuickActionPolicy.Toggle when action.EntityId.StartsWith("cover.", StringComparison.Ordinal) =>
                state switch { "closed" => "opening", "open" => "closing", _ => null },
            QuickActionPolicy.Toggle => state switch { "on" => "off", "off" => "on", _ => null },
            QuickActionPolicy.TurnOn => "on",
            QuickActionPolicy.TurnOff => "off",
            QuickActionPolicy.OpenCover => "opening",
            QuickActionPolicy.CloseCover => "closing",
            _ => null
        };
        return next is null ? null : new(next);
    }
}

public static partial class QuickActionPolicy
{
    // Home Assistant's CoverEntityFeature flags.
    private const int CoverOpen = 1;
    private const int CoverClose = 2;
    private const int CoverStop = 8;
    private const int MediaPlayerVolumeSet = 4;

    public const int MaximumActions = 16;
    public const string Toggle = "toggle";
    public const string TurnOn = "turn_on";
    public const string TurnOff = "turn_off";
    public const string Run = "run";
    public const string OpenCover = "open_cover";
    public const string CloseCover = "close_cover";
    public const string StopCover = "stop_cover";
    public const string Brightness = "brightness";
    public const string Volume = "volume";
    public const string ViewCamera = "view_camera";
    public const string OpenMediaPlayer = "open_media_player";

    private static readonly IReadOnlyList<string> ToggleOperations =
        Array.AsReadOnly([Toggle, TurnOn, TurnOff]);
    private static readonly IReadOnlyList<string> RunOperations = Array.AsReadOnly([Run]);
    private static readonly IReadOnlyList<string> LightLevelOperations = Array.AsReadOnly([Toggle, TurnOn, TurnOff, Brightness]);
    private static readonly IReadOnlyList<string> MediaPlayerOperations = Array.AsReadOnly([OpenMediaPlayer]);
    private static readonly IReadOnlyList<string> MediaPlayerVolumeOperations = Array.AsReadOnly([OpenMediaPlayer, Volume]);
    private static readonly IReadOnlyList<string> CameraOperations = Array.AsReadOnly([ViewCamera]);
    private static readonly IReadOnlyList<string> CoverOperations =
        Array.AsReadOnly([Toggle, OpenCover, CloseCover, StopCover]);
    private static readonly IReadOnlyList<string> NoOperations = Array.Empty<string>();

    public static QuickActionDefinition Create(string? entityId, string? label, string? icon, string? operation,
        QuickActionSize size = QuickActionSize.Auto, string? cameraEntityId = null, bool? requireConfirmation = null)
    {
        var id = entityId?.Trim() ?? "";
        if (!IsSupportedEntityId(id))
            throw new ArgumentException("Choose a supported Home Assistant entity.", nameof(entityId));

        var name = label?.Trim().Normalize(NormalizationForm.FormC) ?? "";
        if (name.Length is < 1 or > 40 || name.Any(char.IsControl))
            throw new ArgumentException("Enter a label from 1 to 40 characters.", nameof(label));

        var selectedIcon = string.IsNullOrWhiteSpace(icon) ? DefaultIcon(id) : icon.Trim();
        if (!IconPattern().IsMatch(selectedIcon))
            throw new ArgumentException("Choose an icon.", nameof(icon));

        var selectedOperation = operation?.Trim() ?? "";
        if (!AllowedOperations(id).Contains(selectedOperation, StringComparer.Ordinal))
            throw new ArgumentException("Choose an action supported by this entity.", nameof(operation));
        if (!Enum.IsDefined(size))
            throw new ArgumentException("Choose a supported tile size.", nameof(size));

        if (cameraEntityId is not null && (!CameraEntityId.IsValid(cameraEntityId) || !CanShowOnCamera(selectedOperation)))
            throw new ArgumentException("Choose a camera for a button action.", nameof(cameraEntityId));

        return new(id, name, selectedIcon, selectedOperation)
        {
            Size = size,
            CameraEntityId = cameraEntityId,
            RequireConfirmation = cameraEntityId is null || requireConfirmation == DefaultConfirmation(id)
                ? null : requireConfirmation
        };
    }

    public static IReadOnlyList<QuickActionDefinition> ValidateCollection(IEnumerable<QuickActionDefinition>? actions)
    {
        var source = actions?.ToList() ?? [];
        if (source.Count > MaximumActions)
            throw new InvalidDataException($"No more than {MaximumActions} quick actions can be configured.");

        var result = new List<QuickActionDefinition>(source.Count);
        var keys = new HashSet<(string EntityId, string Operation, string? CameraEntityId)>();
        foreach (var action in source)
        {
            if (action is null)
                throw new InvalidDataException("Quick action configuration contains an empty entry.");
            QuickActionDefinition validated;
            try
            {
                validated = Create(action.EntityId, action.Label, action.Icon, action.Operation, action.Size,
                    action.CameraEntityId, action.RequireConfirmation);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException($"Quick action configuration is invalid: {exception.Message}", exception);
            }
            if (!keys.Add((validated.EntityId, validated.Operation, validated.CameraEntityId)))
                throw new InvalidDataException($"The {validated.Operation} action for {validated.EntityId} is configured more than once.");
            result.Add(validated);
        }
        return result;
    }

    public static bool IsLevel(string operation) => operation is Brightness or Volume;

    public static bool IsSupportedEntityId(string? entityId) =>
        entityId is not null && EntityIdPattern().IsMatch(entityId) && AllowedOperations(entityId).Count != 0;

    public static bool OpensPopup(string? operation) => operation is ViewCamera or OpenMediaPlayer;

    public static bool CanShowOnCamera(string? operation) =>
        operation is not null && !OpensPopup(operation) && !IsLevel(operation);

    public static bool DefaultConfirmation(string? entityId) => Domain(entityId) == "cover";

    public static string? ResolveCameraCoverOperation(QuickActionDefinition action, QuickActionState? reading,
        bool hasSeparateCloseAction)
    {
        if (action.CameraEntityId is null || Domain(action.EntityId) != "cover" || reading is null) return null;
        var gate = reading.DeviceClass == "gate" || reading.DeviceClass is null && action.Icon == "mdi:gate";
        var operation = (action.Operation, reading.State) switch
        {
            (StopCover, "opening" or "closing") => StopCover,
            (Toggle, "closed") => OpenCover,
            (Toggle, "open") => CloseCover,
            (OpenCover, "closed") => OpenCover,
            (OpenCover, "open") when gate && !hasSeparateCloseAction => CloseCover,
            (OpenCover, "open") when !gate => OpenCover,
            (CloseCover, "open") => CloseCover,
            (CloseCover, "closed") when !gate => CloseCover,
            _ => null
        };
        return operation is not null && AllowedOperations(action.EntityId, reading.SupportedFeatures ?? 0).Contains(operation)
            ? operation : null;
    }

    public static IReadOnlyList<string> AllowedOperations(string? entityId, int? supportedFeatures = null,
        bool? supportsBrightness = null)
    {
        var domain = Domain(entityId);
        if (domain == "cover")
        {
            if (supportedFeatures is null) return CoverOperations;
            if (supportedFeatures < 0) return NoOperations;
            var operations = new List<string>(4);
            if ((supportedFeatures.Value & (CoverOpen | CoverClose)) == (CoverOpen | CoverClose))
                operations.Add(Toggle);
            if ((supportedFeatures.Value & CoverOpen) != 0) operations.Add(OpenCover);
            if ((supportedFeatures.Value & CoverClose) != 0) operations.Add(CloseCover);
            if ((supportedFeatures.Value & CoverStop) != 0) operations.Add(StopCover);
            return operations;
        }
        return domain switch
        {
            "light" when supportsBrightness != false => LightLevelOperations,
            "light" or "switch" or "input_boolean" or "fan" => ToggleOperations,
            "media_player" when EntityIdPattern().IsMatch(entityId!) =>
                supportedFeatures is null || supportedFeatures >= 0 && (supportedFeatures.Value & MediaPlayerVolumeSet) != 0
                    ? MediaPlayerVolumeOperations : MediaPlayerOperations,
            "script" or "scene" or "button" => RunOperations,
            "camera" when CameraEntityId.IsValid(entityId) => CameraOperations,
            _ => NoOperations
        };
    }

    public static string DefaultIcon(string? entityId) => Domain(entityId) switch
    {
        "light" => "mdi:lightbulb",
        "switch" or "input_boolean" => "mdi:toggle-switch",
        "fan" => "mdi:fan",
        "cover" => "mdi:blinds",
        "script" => "mdi:script-text",
        "scene" => "mdi:palette",
        "button" => "mdi:gesture-tap-button",
        "media_player" => "mdi:volume-high",
        "camera" => "mdi:camera",
        _ => "mdi:home-assistant"
    };

    private static string Domain(string? entityId)
    {
        var dot = entityId?.IndexOf('.') ?? -1;
        return dot > 0 ? entityId![..dot] : "";
    }

    [GeneratedRegex(@"\A[a-z_]+\.[a-z0-9_]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex EntityIdPattern();

    [GeneratedRegex(@"\Amdi:[a-z0-9-]{1,60}\z", RegexOptions.CultureInvariant)]
    private static partial Regex IconPattern();
}
