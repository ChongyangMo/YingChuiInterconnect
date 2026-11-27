using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace YingchuiWindowsHost.Display;

public sealed record CaptureDisplay(string Device, string AdapterID, int X, int Y, int Width, int Height,
    bool Primary, int RefreshRate, bool IsYingchui)
{
    public object Bounds => new { x = X, y = Y, width = Width, height = Height };
}

public static class CaptureDisplays
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Device
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string ID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Monitor
    {
        public int Size;
        public int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(string? parent, uint index, ref Device device, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref Monitor info);
    private delegate bool EnumerateMonitor(IntPtr monitor, IntPtr dc, IntPtr rectangle, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, EnumerateMonitor callback, IntPtr data);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateDC(string driver, string device, IntPtr output, IntPtr mode);
    [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr dc, int index);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);

    public static IReadOnlyList<CaptureDisplay> Enumerate()
    {
        var devices = new Dictionary<string, (string ID, bool Owned)>(StringComparer.OrdinalIgnoreCase);
        var videoIDs = OwnedVideoIDs();
        for (uint index = 0; index < 128; index++)
        {
            var device = new Device { Size = Marshal.SizeOf<Device>() };
            if (!EnumDisplayDevices(null, index, ref device, 0)) break;
            if ((device.Flags & 1) != 0) devices[device.Name] = (device.ID, videoIDs.Any(id =>
                device.Key.Contains(@"\" + id + @"\", StringComparison.OrdinalIgnoreCase)));
        }
        var displays = new List<CaptureDisplay>();
        EnumerateMonitor callback = (monitor, _, _, _) =>
        {
            var info = new Monitor { Size = Marshal.SizeOf<Monitor>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            int refresh = 0;
            var dc = CreateDC("DISPLAY", info.Device, IntPtr.Zero, IntPtr.Zero);
            if (dc != IntPtr.Zero) { try { refresh = GetDeviceCaps(dc, 116); } finally { DeleteDC(dc); } }
            var adapter = devices.GetValueOrDefault(info.Device, ("", false));
            displays.Add(new(info.Device, adapter.Item1, info.Left, info.Top,
                info.Right - info.Left, info.Bottom - info.Top, (info.Flags & 1) != 0, refresh, adapter.Item2));
            return true;
        };
        if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero)) throw new IOException("无法枚举 Windows 显示屏");
        GC.KeepAlive(callback);
        return displays;
    }
    private static IReadOnlyList<string> OwnedVideoIDs()
    {
        var result = new List<string>();
        // 使用本程序创建的 PnP 实例关联显示屏，硬件 ID 本身不能区分其他软件安装的同类驱动。
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\ROOT\YINGCHUIVDD");
        if (root == null) return result;
        foreach (var instance in root.GetSubKeyNames())
        {
            using var parameters = root.OpenSubKey(instance + @"\Device Parameters");
            if (parameters?.GetValue("VideoID") is string text && Guid.TryParse(text, out var id))
                result.Add(id.ToString("B"));
        }
        return result;
    }
    public static CaptureDisplay Primary() => Enumerate().SingleOrDefault(display => display.Primary)
        ?? throw new IOException("无法读取 Windows 主屏");

    public static CaptureDisplay Select(string preference, int width, int height)
    {
        if (preference == "primary") return Primary();
        var displays = Enumerate().Where(display => display.IsYingchui).ToArray();
        if (displays.Length != 1) throw new IOException("未找到唯一的鹰锤虚拟显示屏，请先完成驱动安装并启用显示屏");
        var selected = displays[0];
        if (selected.Width != width || selected.Height != height)
            throw new IOException($"虚拟桌面当前为 {selected.Width}×{selected.Height}，需要设置为 iPad 原生 {width}×{height}");
        return selected;
    }
}
