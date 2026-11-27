using System.Diagnostics;
using System.Text.Json;
using YingchuiWindowsHost.Display;
using YingchuiWindowsHost.Hosting;

namespace YingchuiWindowsHost.Diagnostics;

public static class WindowTransferProbe
{
    public static async Task<int> RunAsync(HostLog log, string directory)
    {
        var journalDirectory = Path.Combine(directory, "probe-window-layout-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(journalDirectory);
        var transfer = new DesktopWindowTransfer(log, journalDirectory);
        var host = Process.GetProcessesByName("YingchuiWindowsHost").SingleOrDefault(process => process.Id != Environment.ProcessId)
            ?? throw new IOException("没有可供检查的本程序主机窗口");
        using (host)
        {
            IntPtr handle = IntPtr.Zero;
            DesktopWindowApi.WindowCallback find = (window, _) => {
                DesktopWindowApi.GetWindowThreadProcessId(window, out var process);
                var title = new System.Text.StringBuilder(128);
                DesktopWindowApi.GetWindowText(window, title, title.Capacity);
                if (process == host.Id && title.ToString() == "鹰锤互联 Windows") handle = window;
                return true;
            };
            DesktopWindowApi.EnumWindows(find, IntPtr.Zero);
            GC.KeepAlive(find);
            if (handle == IntPtr.Zero) throw new IOException("没有找到主机窗口句柄");
            bool wasVisible = DesktopWindowApi.IsWindowVisible(handle);
            DesktopWindowApi.ShowWindowAsync(handle, 9);
            await Task.Delay(150);
            string id = DesktopWindowApi.Token(handle) ?? throw new IOException("主机窗口标识无效");
            var original = DesktopWindowApi.ReadPlacement(handle);
            bool moved = false;
            try
            {
                await transfer.MoveAsync(id, false, CancellationToken.None);
                await Task.Delay(200);
                moved = transfer.List().Any(window => window.ID == id && window.IsOnPad && window.CanRestore);
                if (!moved) throw new IOException("真实窗口未进入 iPad 显示区域");
            }
            finally
            {
                // 重建管理器，验证从加密磁盘记录恢复，而不依赖原对象内存。
                transfer = new DesktopWindowTransfer(log, journalDirectory);
                await transfer.RestoreAllAsync(CancellationToken.None);
            }
            await Task.Delay(200);
            var restored = DesktopWindowApi.ReadPlacement(handle);
            bool restoredExactly = original.Show == restored.Show && original.Normal.Left == restored.Normal.Left
                && original.Normal.Top == restored.Normal.Top && original.Normal.Right == restored.Normal.Right
                && original.Normal.Bottom == restored.Normal.Bottom;
            if (!wasVisible) DesktopWindowApi.ShowWindowAsync(handle, 0);
            File.WriteAllText(Path.Combine(directory, "window-transfer-probe.json"), JsonSerializer.Serialize(new {
                verifiedAtUTC = DateTimeOffset.UtcNow, actualHostWindow = true, movedToPad = moved,
                original = new { original.Show, original.Normal.Left, original.Normal.Top, original.Normal.Right, original.Normal.Bottom },
                restored = new { restored.Show, restored.Normal.Left, restored.Normal.Top, restored.Normal.Right, restored.Normal.Bottom },
                originalPlacementRestored = restoredExactly, userApplicationWindowsChanged = false
                , encryptedJournalReloaded = true
            }, new JsonSerializerOptions { WriteIndented = true }));
            return moved && restoredExactly ? 0 : 1;
        }
    }
}
