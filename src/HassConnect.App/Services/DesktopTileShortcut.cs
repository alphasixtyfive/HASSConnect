using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using HassConnect.Core;

namespace HassConnect.App.Services;

internal static class DesktopTileShortcut
{
    internal static string SuggestedName(QuickActionDefinition tile)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var label = string.Concat(tile.Label.Where(character => !invalid.Contains(character))).TrimStart().TrimEnd(' ', '.');
        return label.Length == 0 ? "HASS Connect shortcut" : label;
    }

    internal static void Create(QuickActionDefinition tile, string path)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Windows could not locate HASS Connect.");
        if (!Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The shortcut path must end in .lnk.", nameof(path));

        var icon = tile.Operation == QuickActionPolicy.ViewCamera ? "camera.ico" : "media-player.ico";
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(exe);
            link.SetWorkingDirectory(AppContext.BaseDirectory);
            link.SetArguments($"{QuickActionLaunch.Option} {tile.EntityId}");
            link.SetDescription($"Open {tile.Label} in HASS Connect");
            link.SetIconLocation(Path.Combine(AppContext.BaseDirectory, "Assets", icon), 0);
            ((IPersistFile)link).Save(path, false);
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(nint path, int characters, nint findData, uint flags);
        void GetIDList(out nint idList);
        void SetIDList(nint idList);
        void GetDescription(nint description, int characters);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectory(nint directory, int characters);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments(nint arguments, int characters);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out ushort key);
        void SetHotkey(ushort key);
        void GetShowCmd(out int command);
        void SetShowCmd(int command);
        void GetIconLocation(nint iconPath, int characters, out int iconIndex);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int iconIndex);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
