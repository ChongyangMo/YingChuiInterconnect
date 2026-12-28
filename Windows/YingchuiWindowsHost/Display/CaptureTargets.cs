namespace YingchuiWindowsHost.Display;

public sealed record CaptureTarget(string ID, string Title, CaptureDisplay Bounds, IReadOnlyList<CaptureDisplay> Displays)
{
    public string CaptureDevices => string.Join("|", Displays.Select(display => display.Device));
    public object Descriptor => new { id = ID, title = Title, width = Bounds.Width, height = Bounds.Height,
        isPrimary = Bounds.Primary, isVirtual = Bounds.IsYingchui, isOverview = ID == "overview" };
}

public static class CaptureTargets
{
    public static IReadOnlyList<CaptureTarget> Enumerate()
    {
        var displays = CaptureDisplays.Enumerate();
        var physical = displays.Where(display => !display.IsYingchui).OrderBy(display => display.Device, StringComparer.OrdinalIgnoreCase).ToArray();
        var result = new List<CaptureTarget>();
        foreach (var display in physical)
        {
            string number = new(display.Device.Where(char.IsAsciiDigit).ToArray());
            result.Add(new(display.Device, "显示器 " + number + (display.Primary ? "（主屏）" : ""), display, [display]));
        }
        if (physical.Length > 1)
        {
            int x = physical.Min(display => display.X), y = physical.Min(display => display.Y);
            int width = physical.Max(display => display.X + display.Width) - x;
            int height = physical.Max(display => display.Y + display.Height) - y;
            result.Add(new("overview", "全部屏幕", new("overview", "", x, y, width, height, false, physical.Min(display => display.RefreshRate), false), physical));
        }
        foreach (var display in displays.Where(display => display.IsYingchui))
            result.Add(new("native", "iPad 原生屏", display, [display]));
        return result;
    }
    public static object[] Catalog() => Enumerate().Select(target => target.Descriptor).ToArray();
    public static CaptureTarget Select(string preference, string? requested)
    {
        var targets = Enumerate();
        if (!string.IsNullOrEmpty(requested))
        {
            return targets.SingleOrDefault(target => target.ID == requested)
                ?? throw new InvalidDataException("所选显示器已断开，请重新选择显示器");
        }
        if (preference == "native")
        {
            var nativeTarget = targets.SingleOrDefault(target => target.ID == "native");
            if (nativeTarget != null) return nativeTarget;
        }
        return targets.FirstOrDefault(target => target.Bounds.Primary)
            ?? targets.FirstOrDefault()
            ?? throw new InvalidDataException("未找到可用的 Windows 显示器");
    }
}
