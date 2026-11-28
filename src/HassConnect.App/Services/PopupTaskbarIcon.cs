using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;

namespace HassConnect.App.Services;

internal static class PopupTaskbarIcon
{
    private static readonly Guid AppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

    internal static void Apply(Window window, string icon, string appId)
    {
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", $"{icon}.ico"));
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        try
        {
            var storeId = typeof(IPropertyStore).GUID;
            Marshal.ThrowExceptionForHR(SHGetPropertyStoreForWindow(hwnd, in storeId, out var store));
            try
            {
                // These windows are opened from HASS Connect and have no separate launch command.
                Marshal.ThrowExceptionForHR(store.SetValue(new(AppUserModel, 9), new() { Type = 11, Boolean = -1 }));
                var value = Marshal.StringToCoTaskMemUni(appId);
                try
                {
                    Marshal.ThrowExceptionForHR(store.SetValue(new(AppUserModel, 5), new() { Type = 31, String = value }));
                }
                finally { Marshal.FreeCoTaskMem(value); }
            }
            finally { Marshal.ReleaseComObject(store); }
        }
        catch (COMException ex) { AppLog.Write("Set popup taskbar identity", ex); }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHGetPropertyStoreForWindow(nint hwnd, in Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropertyKey(Guid Format, uint Id);

    // Native PROPVARIANT has a 16-byte union on x64.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropertyValue
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal short Boolean;
        [FieldOffset(8)] internal nint String;
    }

    [ComImport]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropertyValue value);
        [PreserveSig] int SetValue(in PropertyKey key, in PropertyValue value);
    }
}
