namespace HassConnect.Core;

public static class QuickActionLaunch
{
    public const string Option = "--open-tile";

    public static string? GetEntityId(ReadOnlySpan<string> arguments) =>
        arguments is [Option, var entityId] && QuickActionPolicy.AllowedOperations(entityId).Any(QuickActionPolicy.OpensPopup)
            ? entityId : null;
}
