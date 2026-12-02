using System.Runtime.InteropServices;

namespace YingchuiWindowsHost.Input;

public static class WindowsKeyboardLanguage
{
    private const uint WmInputLangChangeRequest = 0x0050;
    private const uint WmImeControl = 0x0283;
    private const uint SmtoAbortIfHung = 0x0002;
    private const int ImcGetConversionMode = 0x0001;
    private const int ImcSetConversionMode = 0x0002;
    private const int ImcSetOpenStatus = 0x0006;
    private const int ImeCmodeNative = 0x0001;
    private const int ImeCmodeFullShape = 0x0008;
    private const int ImeCmodeSymbol = 0x0400;
    private const ushort LangChinesePrimary = 0x04;
    private const ushort LangChineseSimplified = 0x0804;
    private const ushort LangEnglishPrimary = 0x09;
    private const ushort LangEnglishUs = 0x0409;

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint threadId);
    [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int count, [Out] IntPtr[]? layouts);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
    [DllImport("imm32.dll")] private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hwnd);

    public static IntPtr ActiveTarget()
    {
        IntPtr foreground = GetForegroundWindow();
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        if (GetGUIThreadInfo(0, ref info))
        {
            if (info.Focus != IntPtr.Zero) return info.Focus;
            if (info.Active != IntPtr.Zero) return info.Active;
        }
        return foreground;
    }

    public static IntPtr Select(string language, bool throwIfMissing = true)
    {
        if (language is not ("english" or "pinyin"))
            throw new InvalidDataException("不支持的输入法语言");

        var layouts = InstalledLayouts();
        IntPtr chineseLayout = FindLayout(layouts, LangChineseSimplified, LangChinesePrimary);
        IntPtr englishLayout = FindLayout(layouts, LangEnglishUs, LangEnglishPrimary);

        if (language == "pinyin" && chineseLayout == IntPtr.Zero)
        {
            if (throwIfMissing) throw new InvalidOperationException("Windows 未安装中文输入法");
            return IntPtr.Zero;
        }

        IntPtr foreground = GetForegroundWindow();
        IntPtr target = ActiveTarget();
        if (target == IntPtr.Zero) return IntPtr.Zero;

        uint threadId = GetWindowThreadProcessId(target, out _);
        IntPtr currentLayout = GetKeyboardLayout(threadId);

        if (language == "pinyin")
        {
            if (PrimaryLanguage(currentLayout) != LangChinesePrimary)
                SwitchLayout(target, foreground, threadId, chineseLayout, LangChinesePrimary);

            IntPtr imeWindow = ResolveImeWindow(target, foreground);
            if (imeWindow != IntPtr.Zero)
            {
                SendImeControl(imeWindow, ImcSetOpenStatus, (IntPtr)1, out _);
                int currentMode = SendImeControl(imeWindow, ImcGetConversionMode, IntPtr.Zero, out var modeResult)
                    ? unchecked((int)modeResult.ToInt64())
                    : 0;
                int desiredMode = (currentMode & ~ImeCmodeFullShape) | ImeCmodeNative | ImeCmodeSymbol;
                SendImeControl(imeWindow, ImcSetConversionMode, (IntPtr)desiredMode, out _);
            }
            return target;
        }

        IntPtr englishImeWindow = ResolveImeWindow(target, foreground);
        if (englishImeWindow != IntPtr.Zero && PrimaryLanguage(currentLayout) == LangChinesePrimary)
        {
            SendImeControl(englishImeWindow, ImcSetConversionMode, IntPtr.Zero, out _);
            SendImeControl(englishImeWindow, ImcSetOpenStatus, IntPtr.Zero, out _);
        }
        else if (englishLayout != IntPtr.Zero && PrimaryLanguage(currentLayout) != LangEnglishPrimary)
        {
            SwitchLayout(target, foreground, threadId, englishLayout, LangEnglishPrimary);
        }
        else if (englishImeWindow != IntPtr.Zero)
        {
            SendImeControl(englishImeWindow, ImcSetConversionMode, IntPtr.Zero, out _);
            SendImeControl(englishImeWindow, ImcSetOpenStatus, IntPtr.Zero, out _);
        }
        return target;
    }

    private static IntPtr[] InstalledLayouts()
    {
        int count = GetKeyboardLayoutList(0, null);
        if (count <= 0) return [];
        var layouts = new IntPtr[count];
        int actual = GetKeyboardLayoutList(count, layouts);
        return actual > 0 ? layouts[..actual] : [];
    }

    private static IntPtr FindLayout(IntPtr[] layouts, ushort exactLanguage, ushort primaryLanguage)
    {
        foreach (var layout in layouts)
            if (LanguageId(layout) == exactLanguage) return layout;
        foreach (var layout in layouts)
            if (PrimaryLanguage(layout) == primaryLanguage) return layout;
        return IntPtr.Zero;
    }

    private static void SwitchLayout(IntPtr target, IntPtr foreground, uint threadId, IntPtr layout, ushort expectedPrimary)
    {
        PostMessage(target, WmInputLangChangeRequest, IntPtr.Zero, layout);
        if (foreground != IntPtr.Zero && foreground != target)
            PostMessage(foreground, WmInputLangChangeRequest, IntPtr.Zero, layout);
        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (PrimaryLanguage(GetKeyboardLayout(threadId)) == expectedPrimary) break;
            Thread.Sleep(15);
        }
    }

    private static IntPtr ResolveImeWindow(IntPtr target, IntPtr foreground)
    {
        IntPtr imeWindow = ImmGetDefaultIMEWnd(target);
        if (imeWindow == IntPtr.Zero && foreground != IntPtr.Zero && foreground != target)
            imeWindow = ImmGetDefaultIMEWnd(foreground);
        return imeWindow;
    }

    private static bool SendImeControl(IntPtr imeWindow, int command, IntPtr argument, out IntPtr result) =>
        SendMessageTimeout(imeWindow, WmImeControl, (IntPtr)command, argument, SmtoAbortIfHung, 500, out result) != IntPtr.Zero;

    private static ushort LanguageId(IntPtr layout) => unchecked((ushort)(layout.ToInt64() & 0xFFFF));
    private static ushort PrimaryLanguage(IntPtr layout) => unchecked((ushort)(LanguageId(layout) & 0x03FF));
}
