using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace YingchuiWindowsHost.Display;

internal static class DesktopWindowApi
{
    [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct Placement { public uint Size, Flags, Show; public Point Min, Max; public Rect Normal; }
    internal delegate bool WindowCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] internal static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassName(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll")] internal static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr window, out Rect rectangle);
    [DllImport("user32.dll")] internal static extern bool GetWindowPlacement(IntPtr window, ref Placement placement);
    [DllImport("user32.dll")] internal static extern bool SetWindowPlacement(IntPtr window, ref Placement placement);
    [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(IntPtr window, uint attribute, out int value, int size);
    internal static string? Token(IntPtr window)
    {
        if (!IsWindow(window)) return null;
        GetWindowThreadProcessId(window, out var id);
        if (id == Environment.ProcessId) return null;
        try {
            using var process = Process.GetProcessById((int)id);
            if (process.ProcessName is "StartMenuExperienceHost" or "ShellExperienceHost" or "SearchHost" or "TextInputHost" or "LockApp") return null;
            return $"{id}:{window.ToInt64():X}:{process.StartTime.ToUniversalTime().Ticks}";
        }
        catch (Exception error) when (error is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }
    internal static IntPtr Resolve(string token)
    {
        var pieces = token.Split(':');
        if (pieces.Length != 3 || !long.TryParse(pieces[1], System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out long value)) return IntPtr.Zero;
        var window = new IntPtr(value);
        return Token(window) == token ? window : IntPtr.Zero;
    }
    internal static Placement ReadPlacement(IntPtr window)
    {
        var placement = new Placement { Size = (uint)Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(window, ref placement)) throw new IOException("无法读取窗口原位置");
        return placement;
    }
}
