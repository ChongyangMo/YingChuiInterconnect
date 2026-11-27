using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using YingchuiWindowsHost.Display;

namespace YingchuiWindowsHost.Input;

public sealed class WindowsCursor
{
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct CursorInfo { public uint Size, Flags; public IntPtr Cursor; public Point Position; }
    [StructLayout(LayoutKind.Sequential)] private struct IconInfo { public int IsIcon; public uint HotX, HotY; public IntPtr Mask, Color; }
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr cursor, out IconInfo info);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    private IntPtr previousHandle;
    private object? shape;
    private volatile CaptureDisplay display = CaptureDisplays.Primary();
    private volatile IReadOnlyList<CaptureDisplay>? regions;
    public void SetDisplay(CaptureDisplay value, IReadOnlyList<CaptureDisplay>? captureRegions = null)
    { regions = captureRegions; display = value; }
    public Dictionary<string, object?> Snapshot(ulong acknowledgedInput, bool includeShape)
    {
        var info = new CursorInfo { Size = (uint)Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref info)) throw new IOException("无法读取系统光标");
        bool changed = info.Cursor != previousHandle || shape == null;
        if (changed && info.Cursor != IntPtr.Zero && GetIconInfo(info.Cursor, out var iconInfo))
        {
            try
            {
                using var icon = System.Drawing.Icon.FromHandle(info.Cursor);
                using var bitmap = icon.ToBitmap();
                using var bytes = new MemoryStream(); bitmap.Save(bytes, ImageFormat.Png);
                shape = new { png = Convert.ToBase64String(bytes.ToArray()), width = bitmap.Width, height = bitmap.Height,
                    hotSpot = new { x = iconInfo.HotX, y = iconInfo.HotY } };
                previousHandle = info.Cursor;
            }
            finally { if (iconInfo.Mask != IntPtr.Zero) DeleteObject(iconInfo.Mask); if (iconInfo.Color != IntPtr.Zero) DeleteObject(iconInfo.Color); }
        }
        var selected = display;
        var bounds = selected.Bounds;
        var displays = regions ?? [selected];
        bool inside = displays.Any(region => info.Position.X >= region.X && info.Position.X < region.X + region.Width
            && info.Position.Y >= region.Y && info.Position.Y < region.Y + region.Height);
        return new() { ["position"] = new { x = info.Position.X, y = info.Position.Y }, ["captureBounds"] = bounds,
            ["displays"] = displays.Select(region => region.Bounds).ToArray(), ["visible"] = info.Flags == 1 && inside, ["acknowledgedInput"] = acknowledgedInput,
            ["shape"] = includeShape || changed ? shape : null };
    }
}
