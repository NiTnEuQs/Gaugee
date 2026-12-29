using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32.SafeHandles;

namespace Gaugee;

[StructLayout(LayoutKind.Sequential)]
record struct PropKey(Guid Fmt, uint Pid);

record HidInfo(string Path, ushort Vid, ushort Pid, ushort UsagePage, ushort Usage, int InputLen, int OutputLen, int FeatureLen);

/// <summary>Accès Win32 : arbre des périphériques, HID et placement des fenêtres.</summary>
static class Native
{
    static readonly Guid HidInterface = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    // ---- Arbre des périphériques ----
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out int len, string? filter, uint flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string? filter, [Out] char[] buffer, int len, uint flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint node, ref PropKey key, out uint type, byte[] buffer, ref int size, uint flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_SizeW(out int len, in Guid cls, string id, uint flags);
    [DllImport("cfgmgr32", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(in Guid cls, string id, [Out] char[] buffer, int len, uint flags);

    static string[] Split(char[] buffer) => new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);

    public static string[] PresentDevices()
    {
        const uint present = 0x100;
        // La liste peut grandir entre les deux appels si on branche un appareil : on réessaie.
        for (int i = 0; i < 3; i++)
        {
            if (CM_Get_Device_ID_List_SizeW(out int len, null, present) != 0) break;
            var buffer = new char[len];
            if (CM_Get_Device_ID_ListW(null, buffer, len, present) == 0) return Split(buffer);
        }
        throw new IOException("Liste des périphériques Windows indisponible.");
    }

    public static uint? Locate(string id) => CM_Locate_DevNodeW(out uint node, id, 0) == 0 ? node : null;

    public static byte[]? Property(uint node, PropKey key)
    {
        var buffer = new byte[2048];
        int size = buffer.Length;
        return CM_Get_DevNode_PropertyW(node, ref key, out _, buffer, ref size, 0) == 0 && size > 0 ? buffer[..size] : null;
    }

    public static string? Text(uint node, PropKey key) =>
        Property(node, key) is { } b ? Encoding.Unicode.GetString(b).TrimEnd('\0').Trim() is { Length: > 0 } s ? s : null : null;

    // ---- HID ----
    [StructLayout(LayoutKind.Sequential)] struct Attributes { public int Size; public ushort Vid, Pid, Version; }
    [StructLayout(LayoutKind.Sequential, Size = 64)] struct Caps { public ushort Usage, UsagePage, InputLen, OutputLen, FeatureLen; }
    [DllImport("hid")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref Attributes a);
    [DllImport("hid")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
    [DllImport("hid")] static extern bool HidD_FreePreparsedData(IntPtr data);
    [DllImport("hid")] static extern int HidP_GetCaps(IntPtr data, out Caps caps);
    [DllImport("hid")] public static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buffer, int len);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

    static SafeFileHandle Open(string path, uint access) => CreateFileW(path, access, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);

    public static FileStream OpenHid(string path)
    {
        var handle = Open(path, 0xC0000000);
        if (handle.IsInvalid) throw new IOException("Périphérique HID inaccessible.");
        return new FileStream(handle, FileAccess.ReadWrite, 0, true);
    }

    public static HidInfo? Hid(string id)
    {
        if (CM_Get_Device_Interface_List_SizeW(out int len, HidInterface, id, 0) != 0 || len < 2) return null;
        var buffer = new char[len];
        if (CM_Get_Device_Interface_ListW(HidInterface, id, buffer, len, 0) != 0 || Split(buffer).FirstOrDefault() is not { } path) return null;
        using var handle = Open(path, 0);
        var a = new Attributes { Size = Marshal.SizeOf<Attributes>() };
        if (handle.IsInvalid || !HidD_GetAttributes(handle, ref a) || !HidD_GetPreparsedData(handle, out var data)) return null;
        try
        {
            const int success = 0x00110000;
            return HidP_GetCaps(data, out var c) == success
                ? new(path, a.Vid, a.Pid, c.UsagePage, c.Usage, c.InputLen, c.OutputLen, c.FeatureLen) : null;
        }
        finally { HidD_FreePreparsedData(data); }
    }

    // ---- Écrans ----
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    struct TargetName
    {
        public int Type, Size;
        public long Adapter;
        public uint Id, Flags, Technology;
        public ushort Maker, Product;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Path;
    }
    [DllImport("user32")] static extern int GetDisplayConfigBufferSizes(uint flags, out int paths, out int modes);
    [DllImport("user32")] static extern int QueryDisplayConfig(uint flags, ref int paths, [Out] byte[] pathInfo, ref int modes, [Out] byte[] modeInfo, IntPtr topology);
    [DllImport("user32")] static extern int DisplayConfigGetDeviceInfo(ref TargetName name);

    /// <summary>Écrans allumés sur le bureau, avec leur prise (DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY).</summary>
    public static List<(string Path, string Name, uint Technology)> Monitors()
    {
        const uint active = 2;
        const int pathSize = 72, modeSize = 64, target = 20; // DISPLAYCONFIG_PATH_INFO, _MODE_INFO, position de targetInfo
        var found = new List<(string, string, uint)>();
        if (GetDisplayConfigBufferSizes(active, out int paths, out int modes) != 0) return found;
        var info = new byte[paths * pathSize];
        if (QueryDisplayConfig(active, ref paths, info, ref modes, new byte[modes * modeSize], IntPtr.Zero) != 0) return found;
        for (int i = 0; i < paths; i++)
        {
            int at = i * pathSize + target;
            var name = new TargetName { Type = 2, Size = Marshal.SizeOf<TargetName>(), Adapter = BitConverter.ToInt64(info, at), Id = BitConverter.ToUInt32(info, at + 8) };
            if (DisplayConfigGetDeviceInfo(ref name) == 0) found.Add((name.Path, name.Name, name.Technology));
        }
        return found;
    }

    // ---- Fenêtres ----
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int L, T, R, B; }
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint flags);
    [DllImport("user32")] static extern int GetWindowLongW(IntPtr h, int index);
    [DllImport("user32")] static extern int SetWindowLongW(IntPtr h, int index, int value);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    const uint NoSize = 1, NoMove = 2, NoActivate = 0x10;
    static readonly IntPtr TopMost = new(-1);
    static IntPtr Handle(Window w) => new WindowInteropHelper(w).EnsureHandle();

    /// <summary>Place la fenêtre dans la zone (pixels physiques) ; ax/ay vont de 0 (gauche/haut) à 1 (droite/bas).</summary>
    public static void Place(Window w, System.Drawing.Rectangle area, double ax, double ay, int margin)
    {
        var h = Handle(w);
        // En changeant d'écran, la fenêtre prend d'abord l'échelle (DPI) de l'écran cible avant d'être mesurée.
        if (System.Windows.Forms.Screen.FromHandle(h).WorkingArea != area)
            SetWindowPos(h, TopMost, area.X + area.Width / 2, area.Y + area.Height / 2, 0, 0, NoSize | NoActivate);
        w.UpdateLayout();
        var size = Bounds(w).Size;
        int x = area.X + margin + (int)Math.Round((area.Width - 2 * margin - size.Width) * ax);
        int y = area.Y + margin + (int)Math.Round((area.Height - 2 * margin - size.Height) * ay);
        SetWindowPos(h, TopMost, x, y, 0, 0, NoSize | NoActivate);
    }

    /// <summary>Contour de la fenêtre, en pixels physiques.</summary>
    public static System.Drawing.Rectangle Bounds(Window w)
    {
        GetWindowRect(Handle(w), out var r);
        return System.Drawing.Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
    }

    public static void BringToTop(Window w) => SetWindowPos(Handle(w), TopMost, 0, 0, 0, 0, NoSize | NoMove | NoActivate);

    /// <summary>Laisse ou non passer les clics ; la fenêtre ne prend jamais le focus et n'apparaît pas dans Alt+Tab.</summary>
    public static void SetClickThrough(Window w, bool on) =>
        SetWindowLongW(Handle(w), -20, GetWindowLongW(Handle(w), -20) & ~0x20 | (on ? 0x20 : 0) | 0x80 | 0x08000000);

    public static void RoundCorners(Window w)
    {
        int round = 2;
        DwmSetWindowAttribute(Handle(w), 33, ref round, sizeof(int));
    }
}
