using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace DiscRenamer;

/// <summary>
/// Taskbar pinning: the app runs under a fixed AppUserModelID and keeps a Start-menu shortcut with the same ID and
/// icon, so a pinned taskbar icon and the running window are always the same button. (Windows only lets the user pin:
/// right-click the taskbar button → Pin to taskbar.)
/// </summary>
public static class Shortcut
{
    public const string AppId = "DiscRenamer.App";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    public static void SetAppId() { try { SetCurrentProcessExplicitAppUserModelID(AppId); } catch { } }

    public static string LinkPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "DiscRenamer.lnk");

    /// <summary>Creates or repairs the Start-menu shortcut when it is missing or points somewhere else.</summary>
    public static void Ensure()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            // test copies (temp folders) must not take over the shortcut
            if (exe.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase)) return;

            var link = (IShellLinkW)new CShellLink();
            if (File.Exists(LinkPath))
            {
                ((IPersistFile)link).Load(LinkPath, 0);
                var sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                if (string.Equals(sb.ToString(), exe, StringComparison.OrdinalIgnoreCase) && HasAppId(link)) return;
                link = (IShellLinkW)new CShellLink();
            }
            link.SetPath(exe);
            link.SetWorkingDirectory(Path.GetDirectoryName(exe));
            link.SetIconLocation(exe, 0);
            link.SetDescription("Rename DVD/Blu-ray rips and their covers");
            var store = (IPropertyStore)link;
            var key = AppIdKey;
            var pv = new PropVariant { vt = 31 /* VT_LPWSTR */, p = Marshal.StringToCoTaskMemUni(AppId) };
            try { store.SetValue(ref key, ref pv); store.Commit(); }
            finally { Marshal.FreeCoTaskMem(pv.p); }
            Directory.CreateDirectory(Path.GetDirectoryName(LinkPath));
            ((IPersistFile)link).Save(LinkPath, true);
        }
        catch { }
    }

    static bool HasAppId(IShellLinkW link)
    {
        try
        {
            var key = AppIdKey;
            ((IPropertyStore)link).GetValue(ref key, out var pv);
            return pv.vt == 31 && Marshal.PtrToStringUni(pv.p) == AppId;
        }
        catch { return false; }
    }

    static PropertyKey AppIdKey => new() { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PropertyKey { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr p; }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class CShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint cProps);
        void GetAt(uint iProp, out PropertyKey pkey);
        void GetValue(ref PropertyKey key, out PropVariant pv);
        void SetValue(ref PropertyKey key, ref PropVariant pv);
        void Commit();
    }
}
