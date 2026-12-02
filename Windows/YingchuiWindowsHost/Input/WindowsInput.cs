using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using YingchuiWindowsHost.Protocol;
using YingchuiWindowsHost.Display;

namespace YingchuiWindowsHost.Input;

public sealed class WindowsInput
{
    [StructLayout(LayoutKind.Sequential)] private struct Mouse { public int X, Y; public uint Data, Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public UIntPtr Extra; }
    [StructLayout(LayoutKind.Explicit)] private struct InputData { [FieldOffset(0)] public Mouse Mouse; [FieldOffset(0)] public Keyboard Key; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeInput { public uint Type; public InputData Data; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, NativeInput[] inputs, int size);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int metric);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint mapType);
    [StructLayout(LayoutKind.Sequential)] private struct CursorPoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint point);
    private readonly HashSet<string> buttons = [];
    private readonly object gate = new();
    private Guid? drag;
    private double remainderX, remainderY;
    private ulong latestInput;
    private (ulong Sequence, double X, double Y)? pendingPosition;
    private string? keyboardLanguage;
    private IntPtr lastLanguageTarget;
    public ulong AcknowledgedInput { get; private set; }
    private CaptureDisplay display = CaptureDisplays.Primary();
    private IReadOnlyList<CaptureDisplay>? regions;
    public void SetDisplay(CaptureDisplay value, IReadOnlyList<CaptureDisplay>? captureRegions = null)
    {
        lock (gate) { ReleaseAll(); display = value; regions = captureRegions; }
    }
    public void SetKeyboardLanguage(string language)
    {
        lock (gate)
        {
            lastLanguageTarget = WindowsKeyboardLanguage.Select(language, throwIfMissing: true);
            keyboardLanguage = language;
        }
    }
    private static NativeInput MouseEvent(uint flags, int x = 0, int y = 0, uint data = 0) => new()
    { Type = 0, Data = new() { Mouse = new() { X = x, Y = y, Data = data, Flags = flags } } };
    private static NativeInput KeyEvent(ushort key, bool down, bool unicode = false) => new()
    { Type = 1, Data = new() { Key = new() { Key = unicode ? (ushort)0 : key, Scan = unicode ? key : (ushort)MapVirtualKey(key, 0), Flags = (down ? 0u : 2u) | (unicode ? 4u : 0u) | (!unicode && key is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2E ? 1u : 0u) } } };
    private static void Submit(params NativeInput[] events)
    {
        if (events.Length > 0 && SendInput((uint)events.Length, events, Marshal.SizeOf<NativeInput>()) != events.Length)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows 输入未完整执行，请检查是否处于更高权限窗口或安全桌面");
    }
    private void Move(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || x is < 0 or > 1 || y is < 0 or > 1)
            throw new InvalidDataException("触摸坐标无效");
        var targetX = display.X + x * (display.Width - 1);
        var targetY = display.Y + y * (display.Height - 1);
        if (regions is { Count: > 1 })
        {
            // 总览中的屏间空隙没有可操作桌面，落点收敛到最近的真实显示区域。
            var nearest = regions.Select(region => new {
                X = Math.Clamp(targetX, region.X, region.X + region.Width - 1),
                Y = Math.Clamp(targetY, region.Y, region.Y + region.Height - 1)
            }).MinBy(point => Math.Pow(point.X - targetX, 2) + Math.Pow(point.Y - targetY, 2))!;
            targetX = nearest.X; targetY = nearest.Y;
            if (pendingPosition is { } pending) pendingPosition = (pending.Sequence, targetX, targetY);
        }
        Submit(MouseEvent(0x8001 | 0x4000,
            (int)Math.Round((targetX - GetSystemMetrics(76)) * 65535 / Math.Max(1, GetSystemMetrics(78) - 1)),
            (int)Math.Round((targetY - GetSystemMetrics(77)) * 65535 / Math.Max(1, GetSystemMetrics(79) - 1))));
    }
    private void Button(string name, bool down)
    {
        uint flag = (name, down) switch { ("left", true) => 2, ("left", false) => 4, ("right", true) => 8, ("right", false) => 16, _ => throw new InvalidDataException("鼠标按键无效") };
        // 在注入前记住按下状态，部分执行失败时仍尝试在断开路径释放。
        if (down) buttons.Add(name);
        Submit(MouseEvent(flag));
        if (!down) buttons.Remove(name);
    }
    private void Scroll(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || Math.Abs(x) > 300 || Math.Abs(y) > 300)
            throw new InvalidDataException("滚动位移无效");
        // Windows 横滚轮的正方向与手指推动内容方向相反，纵向正值表示向上滚动。
        remainderX += -x * 2; remainderY += y * 2;
        int horizontal = (int)remainderX, vertical = (int)remainderY;
        remainderX -= horizontal; remainderY -= vertical;
        if (horizontal != 0) Submit(MouseEvent(0x1000, data: unchecked((uint)horizontal)));
        if (vertical != 0) Submit(MouseEvent(0x0800, data: unchecked((uint)vertical)));
    }
    public void Handle(WireMessage message)
    {
        lock (gate)
        {
            if (message.Has("cursorInput"))
            {
                var tagged = message.Json.GetProperty("cursorInput");
                ulong sequence = tagged.GetProperty("sequence").GetUInt64();
                var position = tagged.GetProperty("position");
                double x = position.GetProperty("x").GetDouble(), y = position.GetProperty("y").GetDouble();
                if (sequence <= latestInput || sequence >= 0x0000FFFFFFFFFFFF || !double.IsFinite(x) || !double.IsFinite(y))
                    throw new InvalidDataException("光标输入序号或坐标无效");
                latestInput = sequence;
                pendingPosition = (sequence, x, y);
            }
            switch (message.Kind)
            {
                case "touchInput":
                    var touch = new WireMessage(message.Json.GetProperty("touch"));
                    string phase = touch.RequiredText("phase");
                    if (phase is not ("tap" or "rightTap" or "dragBegan" or "dragMoved" or "dragEnded" or "scroll" or "hover"))
                        throw new InvalidDataException("不支持的触摸阶段");
                    bool isDrag = phase is "dragBegan" or "dragMoved" or "dragEnded";
                    Guid? gestureID = touch.Has("gestureID") ? Guid.Parse(touch.RequiredText("gestureID")) : null;
                    if (isDrag != (gestureID != null) || (phase is "dragMoved" or "dragEnded" && gestureID != drag)
                        || (drag != null && phase is not ("dragMoved" or "dragEnded")))
                        throw new InvalidDataException("触摸手势顺序无效");
                    Move(touch.Number("x"), touch.Number("y"));
                    switch (phase)
                    {
                        case "tap": Button("left", true); Button("left", false); break;
                        case "rightTap": Button("right", true); Button("right", false); break;
                        case "dragBegan": drag = gestureID; Button("left", true); break;
                        case "dragMoved": break;
                        case "dragEnded": Button("left", false); drag = null; break;
                        case "hover": break;
                        case "scroll": Scroll(touch.Number("deltaX"), touch.Number("deltaY")); break;
                        default: throw new InvalidDataException("不支持的触摸阶段");
                    }
                    break;
                case "pointerMove":
                    if (message.Has("cursorInput"))
                    {
                        var position = message.Json.GetProperty("cursorInput").GetProperty("position");
                        Move((position.GetProperty("x").GetDouble() - display.X) / Math.Max(1, display.Width - 1),
                            (position.GetProperty("y").GetDouble() - display.Y) / Math.Max(1, display.Height - 1));
                    }
                    else Submit(MouseEvent(1, (int)Math.Clamp(message.Number("deltaX"), -2000, 2000), (int)Math.Clamp(message.Number("deltaY"), -2000, 2000)));
                    break;
                case "mouseButton": Button(message.RequiredText("button"), message.Boolean("pressed")); break;
                case "scroll": Scroll(message.Number("deltaX"), message.Number("deltaY")); break;
                case "textInput":
                    string text = message.RequiredText("text");
                    if (text.Length is 0 or > 4096) throw new InvalidDataException("输入文字长度无效");
                    foreach (char letter in text) Submit(KeyEvent(letter, true, true), KeyEvent(letter, false, true));
                    break;
                case "keyPress": PressKey(message); break;
                default: throw new InvalidDataException("不支持的控制消息");
            }
            ConfirmPosition();
        }
    }
    public ulong ConfirmPosition()
    {
        lock (gate)
        {
            // 注入返回只代表已排队；系统光标实际到达后再确认，避免客户端提前撤销预测。
            if (pendingPosition is { } pending && GetCursorPos(out var actual)
                && Math.Abs(actual.X - pending.X) <= 2 && Math.Abs(actual.Y - pending.Y) <= 2)
            { AcknowledgedInput = pending.Sequence; pendingPosition = null; }
            return AcknowledgedInput;
        }
    }
    private void PressKey(WireMessage message)
    {
        string key = message.RequiredText("key");
        ushort code = KeyCode(key);
        var modifiers = message.Has("modifiers") ? message.Json.GetProperty("modifiers").EnumerateArray().Select(v => v.GetString()).ToArray() : [];
        var modifierKeys = modifiers.Select(m => m switch { "command" => (ushort)0x11, "control" => (ushort)0x11, "option" => (ushort)0x12, "shift" => (ushort)0x10, _ => throw new InvalidDataException("快捷键修饰键无效") }).Distinct().ToArray();
        if (keyboardLanguage == "pinyin" && modifierKeys.Length == 0 && IsPinyinInputKey(key))
        {
            IntPtr active = WindowsKeyboardLanguage.ActiveTarget();
            if (active != IntPtr.Zero && active != lastLanguageTarget)
                lastLanguageTarget = WindowsKeyboardLanguage.Select("pinyin", throwIfMissing: false);
        }
        try { foreach (var modifier in modifierKeys) Submit(KeyEvent(modifier, true)); Submit(KeyEvent(code, true), KeyEvent(code, false)); }
        finally { foreach (var modifier in modifierKeys.Reverse()) Submit(KeyEvent(modifier, false)); }
    }
    private static bool IsPinyinInputKey(string key) =>
        (key.Length == 7 && key.StartsWith("letter")) || key is "comma" or "period" or "quote" or "semicolon" or "slash" or "leftBracket" or "rightBracket";
    public static ushort KeyCode(string key)
    {
        if (key.Length == 7 && key.StartsWith("letter") && key[6] is >= 'A' and <= 'Z') return key[6];
        if (key.Length == 6 && key.StartsWith("digit") && char.IsAsciiDigit(key[5])) return key[5];
        return key switch
        {
            "escape" => 0x1B, "returnKey" => 0x0D, "tab" => 9, "space" => 0x20, "deleteBackward" => 8,
            "deleteForward" => 0x2E, "arrowLeft" => 0x25, "arrowUp" => 0x26, "arrowRight" => 0x27, "arrowDown" => 0x28,
            "home" => 0x24, "end" => 0x23, "pageUp" => 0x21, "pageDown" => 0x22,
            "minus" => 0xBD, "equal" => 0xBB, "leftBracket" => 0xDB, "rightBracket" => 0xDD,
            "backslash" => 0xDC, "semicolon" => 0xBA, "quote" => 0xDE, "grave" => 0xC0,
            "comma" => 0xBC, "period" => 0xBE, "slash" => 0xBF, _ => throw new InvalidDataException("不支持的按键")
        };
    }
    public void ReleaseAll()
    {
        lock (gate)
        {
            foreach (var button in buttons.ToArray()) { try { Button(button, false); } catch { } }
            buttons.Clear(); drag = null; remainderX = remainderY = 0;
            latestInput = AcknowledgedInput = 0; pendingPosition = null; lastLanguageTarget = IntPtr.Zero;
        }
    }
}
