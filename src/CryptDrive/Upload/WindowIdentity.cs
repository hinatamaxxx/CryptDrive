using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CryptDrive.Upload;

/// <summary>
/// Which taskbar button a window belongs to. CryptDrive's settings and CryptDrive's explorer run in one process, so
/// Windows would stack them on one taskbar button; each gets an AppUserModelID of its own (the window's
/// PKEY_AppUserModel_ID), so they sit side by side, each with its own icon, one click apart.
/// </summary>
internal static class WindowIdentity
{
    /// <summary>The settings window's taskbar button.</summary>
    public const string Settings = "hinatamaxxx.CryptDrive.Settings";

    /// <summary>CryptDrive's explorer (and its transfer window): a taskbar button of their own.</summary>
    public const string Explorer = "hinatamaxxx.CryptDrive.Explorer";

    /// <summary>
    /// Gives <paramref name="window"/> its own taskbar button (<paramref name="appUserModelId"/>) once it has a handle.
    /// </summary>
    public static void Use(Window window, string appUserModelId)
    {
        void Apply() => Set(new WindowInteropHelper(window).Handle, appUserModelId);
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero) Apply();
        else window.SourceInitialized += (_, _) => Apply();
    }

    /// <summary>Sets the window's AppUserModelID; false when Windows did not take it (the window then stays on the app's button).</summary>
    internal static bool Set(IntPtr handle, string appUserModelId)
    {
        if (handle == IntPtr.Zero) return false;
        IPropertyStore? store = null;
        var value = new PropVariant { vt = VT_LPWSTR, pointer = Marshal.StringToCoTaskMemUni(appUserModelId) };
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(handle, ref iid, out store) != 0 || store is null) return false;
            var key = AppUserModelIdKey;
            if (store.SetValue(ref key, ref value) != 0) return false;
            return store.Commit() == 0;
        }
        catch (Exception error) when (error is COMException or EntryPointNotFoundException or DllNotFoundException or InvalidCastException)
        {
            Console.Error.WriteLine($"AppUserModelID: {error.Message}");
            return false;
        }
        finally
        {
            Marshal.FreeCoTaskMem(value.pointer);
            if (store is not null) Marshal.ReleaseComObject(store);
        }
    }

    private const ushort VT_LPWSTR = 31;

    /// <summary>PKEY_AppUserModel_ID.</summary>
    private static readonly PropertyKey AppUserModelIdKey = new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointer;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr handle, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
}
