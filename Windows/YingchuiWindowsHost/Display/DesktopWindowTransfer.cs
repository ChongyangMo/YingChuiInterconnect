using System.Runtime.InteropServices;
using System.Text;
using YingchuiWindowsHost.Hosting;
using static YingchuiWindowsHost.Display.DesktopWindowApi;

namespace YingchuiWindowsHost.Display;

public sealed record DesktopWindowItem(string ID, string Title, bool IsOnPad, bool CanRestore);

public sealed class DesktopWindowTransfer
{
    private readonly HostLog log;
    private readonly DesktopWindowPlacementStore? store;
    private readonly SemaphoreSlim mutation = new(1, 1);
    private sealed record Window(IntPtr Handle, string Token, string Title, Rect Bounds);
    private readonly Dictionary<string, Placement> originals;
    public DesktopWindowTransfer(HostLog log, string? directory = null)
    { this.log = log; store = directory == null ? null : new(directory); originals = store?.Load() ?? []; }
    private static IReadOnlyList<Window> Enumerate()
    {
        var windows = new List<Window>();
        WindowCallback callback = (window, _) =>
        {
            if (!IsWindowVisible(window) || window == GetShellWindow() || (GetWindowLongPtr(window, -20).ToInt64() & 0x80) != 0) return true;
            var windowClass = new StringBuilder(128); GetClassName(window, windowClass, windowClass.Capacity);
            if (windowClass.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow") return true;
            if (DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
            var title = new StringBuilder(512);
            if (GetWindowText(window, title, title.Capacity) == 0 || string.IsNullOrWhiteSpace(title.ToString())) return true;
            if (!GetWindowRect(window, out var rectangle)) return true;
            var token = Token(window);
            if (token != null) windows.Add(new(window, token, title.ToString(), rectangle));
            return true;
        };
        if (!EnumWindows(callback, IntPtr.Zero)) throw new IOException("无法读取电脑窗口列表");
        GC.KeepAlive(callback);
        return windows;
    }
    public IReadOnlyList<DesktopWindowItem> List()
    {
        var pad = CaptureTargets.Select("native", "native").Bounds;
        var windows = Enumerate();
        return windows.OrderBy(window => window.Title, StringComparer.CurrentCultureIgnoreCase).Take(100)
            .Select(window => { lock (originals) return new DesktopWindowItem(window.Token, window.Title, Contains(pad, window.Bounds), originals.ContainsKey(window.Token)); }).ToArray();
    }
    private static bool Contains(CaptureDisplay display, Rect window)
    {
        long x = ((long)window.Left + window.Right) / 2, y = ((long)window.Top + window.Bottom) / 2;
        return x >= display.X && x < display.X + display.Width && y >= display.Y && y < display.Y + display.Height;
    }
    public async Task MoveAsync(string id, bool restore, CancellationToken token)
    {
        await mutation.WaitAsync(token);
        try { await MoveCoreAsync(id, restore, token); }
        finally { mutation.Release(); }
    }
    private async Task MoveCoreAsync(string id, bool restore, CancellationToken token)
    {
        var selected = Enumerate().SingleOrDefault(window => window.Token == id)
            ?? throw new InvalidDataException("所选窗口已关闭或不可操作，请刷新窗口列表");
        if (restore)
        {
            if (!originals.TryGetValue(id, out var placement)) throw new InvalidDataException("没有这个窗口的原位置记录");
            ShowWindowAsync(selected.Handle, 9);
            await Task.Delay(100, token);
            var normal = placement; normal.Show = 1; normal.Flags &= ~2u;
            if (!SetWindowPlacement(selected.Handle, ref normal)) throw new IOException("窗口无法移回原屏幕位置");
            await Task.Delay(100, token);
            if (!SetWindowPlacement(selected.Handle, ref placement)) throw new IOException("窗口无法恢复到原屏幕");
            // 跨 DPI 屏幕的应用可能在收到位置消息后重新计算尺寸，再确认一次原位置。
            await Task.Delay(120, token);
            if (Token(selected.Handle) != id) throw new IOException("恢复期间窗口已关闭");
            var actual = ReadPlacement(selected.Handle);
            if (actual.Show != placement.Show || actual.Normal.Left != placement.Normal.Left || actual.Normal.Top != placement.Normal.Top ||
                actual.Normal.Right != placement.Normal.Right || actual.Normal.Bottom != placement.Normal.Bottom)
            {
                if (!SetWindowPlacement(selected.Handle, ref placement)) throw new IOException("窗口原尺寸恢复失败");
            }
            lock (originals) { originals.Remove(id); store?.Save(originals); }
            log.Write("窗口已移回原屏：" + selected.Title); return;
        }
        var pad = CaptureTargets.Select("native", "native").Bounds;
        bool newlySaved = !originals.ContainsKey(id);
        var original = ReadPlacement(selected.Handle);
        if (newlySaved) {
            lock (originals) {
                originals[id] = original;
                try { store?.Save(originals); } catch { originals.Remove(id); throw; }
            }
        }
        bool moved = false;
        try
        {
            ShowWindowAsync(selected.Handle, 9);
            for (int attempt = 0; attempt < 10; attempt++)
            {
                token.ThrowIfCancellationRequested();
                if (Token(selected.Handle) != id) throw new IOException("移动期间窗口已关闭");
                if (!SetWindowPos(selected.Handle, IntPtr.Zero, pad.X + 24, pad.Y + 24,
                    Math.Clamp(selected.Bounds.Right - selected.Bounds.Left, 80, Math.Max(80, pad.Width - 48)),
                    Math.Clamp(selected.Bounds.Bottom - selected.Bounds.Top, 60, Math.Max(60, pad.Height - 80)), 0x40))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "窗口无法移动到 iPad");
                await Task.Delay(50, token);
                if (GetWindowRect(selected.Handle, out var actual) && Contains(pad, actual)) { moved = true; break; }
            }
            if (!moved) throw new IOException("应用没有接受窗口移动，请在电脑端检查窗口权限或弹窗");
            if ((GetWindowLongPtr(selected.Handle, -16).ToInt64() & 0x10000) != 0) ShowWindowAsync(selected.Handle, 3);
            SetForegroundWindow(selected.Handle);
            log.Write("窗口已移入 iPad 原生屏：" + selected.Title);
        }
        catch
        {
            if (newlySaved && Token(selected.Handle) == id) {
                try { await MoveCoreAsync(id, true, CancellationToken.None); }
                catch (Exception error) { log.Write("窗口恢复记录已保留，等待重试：" + error.Message); }
            }
            throw;
        }
    }
    public async Task<(int Moved, int Failed)> BringAllAsync(bool onlyNew, CancellationToken token)
    {
        await mutation.WaitAsync(token);
        try
        {
            var pad = CaptureTargets.Select("native", "native").Bounds;
            var foreground = GetForegroundWindow();
            var candidates = Enumerate().Reverse().Where(window => !Contains(pad, window.Bounds)
                && (!onlyNew || !originals.ContainsKey(window.Token))).ToArray();
            if (candidates.Length == 0) return (0, 0);
            if (candidates.Length > 256) throw new IOException("可移动窗口过多，停止自动归拢");
            // 批次开始前先落盘所有真实原位置，再移动任何一个窗口。
            lock (originals) {
                foreach (var stale in originals.Keys.Where(id => Resolve(id) == IntPtr.Zero).ToArray()) originals.Remove(stale);
                foreach (var window in candidates) {
                    var handle = Resolve(window.Token);
                    if (handle != IntPtr.Zero && !originals.ContainsKey(window.Token)) originals[window.Token] = ReadPlacement(handle);
                }
                if (originals.Count > 256) throw new IOException("窗口恢复记录过多，停止自动归拢");
                store?.Save(originals);
            }
            int moved = 0, failed = 0;
            foreach (var window in candidates) {
                try { await MoveCoreAsync(window.Token, false, token); moved++; }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) { failed++; log.Write("自动移入窗口失败：" + error.Message); }
            }
            if (candidates.Any(window => window.Handle == foreground) && GetWindowRect(foreground, out var bounds) && Contains(pad, bounds))
                SetForegroundWindow(foreground);
            return (moved, failed);
        }
        finally { mutation.Release(); }
    }
    public async Task<(int Restored, int Failed)> RestoreAllAsync(CancellationToken token)
    {
        await mutation.WaitAsync(token);
        try
        {
            KeyValuePair<string, Placement>[] saved;
            lock (originals) saved = originals.ToArray();
            foreach (var entry in saved) {
                var handle = Resolve(entry.Key);
                if (handle != IntPtr.Zero) ShowWindowAsync(handle, 9);
            }
            if (saved.Length > 0) await Task.Delay(100, token);
            foreach (var entry in saved) {
                var handle = Resolve(entry.Key); var placement = entry.Value;
                placement.Show = 1; placement.Flags &= ~2u;
                if (handle != IntPtr.Zero) SetWindowPlacement(handle, ref placement);
            }
            if (saved.Length > 0) await Task.Delay(100, token);
            foreach (var entry in saved) {
                var handle = Resolve(entry.Key); var placement = entry.Value;
                if (handle != IntPtr.Zero) SetWindowPlacement(handle, ref placement);
            }
            if (saved.Length > 0) await Task.Delay(140, token);
            foreach (var entry in saved) {
                var handle = Resolve(entry.Key); var placement = entry.Value;
                if (handle != IntPtr.Zero) SetWindowPlacement(handle, ref placement);
            }
            if (saved.Length > 0) await Task.Delay(100, token);
            int restored = 0, failed = 0;
            lock (originals) {
                foreach (var entry in saved) {
                    var handle = Resolve(entry.Key);
                    if (handle == IntPtr.Zero) { originals.Remove(entry.Key); continue; }
                    var actual = ReadPlacement(handle); var expected = entry.Value;
                    bool correctDisplay = true;
                    if (expected.Show == 3 && GetWindowRect(handle, out var actualBounds)) {
                        var displays = CaptureDisplays.Enumerate();
                        var originalDisplay = displays.FirstOrDefault(display => Contains(display, expected.Normal));
                        correctDisplay = originalDisplay != null && Contains(originalDisplay, actualBounds);
                    }
                    if (actual.Show == expected.Show && actual.Normal.Left == expected.Normal.Left && actual.Normal.Top == expected.Normal.Top &&
                        actual.Normal.Right == expected.Normal.Right && actual.Normal.Bottom == expected.Normal.Bottom && correctDisplay) {
                        originals.Remove(entry.Key); restored++;
                    } else failed++;
                }
                store?.Save(originals);
            }
            return (restored, failed);
        }
        finally { mutation.Release(); }
    }
}
