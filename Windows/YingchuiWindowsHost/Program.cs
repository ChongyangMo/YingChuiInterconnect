using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using YingchuiWindowsHost.Hosting;
using YingchuiWindowsHost.Security;

namespace YingchuiWindowsHost;

public static class Program
{
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [STAThread]
    public static int Main(string[] arguments)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        try
        {
            var directory = AppContext.BaseDirectory;
            if (arguments.Contains("--display-probe"))
            {
                File.WriteAllText(Path.Combine(directory, "display-probe.json"), System.Text.Json.JsonSerializer.Serialize(
                    Display.CaptureDisplays.Enumerate(), new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }
            var settings = HostSettings.Load(directory);
            var log = new HostLog(directory);
            if (arguments.Contains("--capture-probe")) return Diagnostics.CaptureProbe.RunAsync(settings, log, directory).GetAwaiter().GetResult();
            if (arguments.Contains("--multidisplay-probe")) return Diagnostics.MultiDisplayProbe.RunAsync(settings, log, directory).GetAwaiter().GetResult();
            if (arguments.Contains("--window-transfer-probe")) return Diagnostics.WindowTransferProbe.RunAsync(log, directory).GetAwaiter().GetResult();
            using var single = new Mutex(true, "Local\\YingchuiWindowsHost-" + settings.Port, out var created);
            bool ownsMutex = created;
            if (!ownsMutex)
            {
                ownsMutex = ReplaceExistingInstance(single, settings.Port, log);
                if (!ownsMutex)
                {
                    System.Windows.MessageBox.Show("无法结束旧的 Windows 主机实例，请先从托盘退出后重试。", "鹰锤互联");
                    return 1;
                }
            }
            try
            {
                using var stopEvent = new EventWaitHandle(false, EventResetMode.AutoReset, StopEventName(settings.Port));
                stopEvent.Reset();
                using var identity = new HostIdentity(directory);
                var server = new HostServer(settings, identity, log);
                var application = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var window = new HostWindow(server, application);
                var registration = ThreadPool.RegisterWaitForSingleObject(stopEvent, (_, _) => window.RequestExit(), null, Timeout.Infinite, true);
                application.Startup += async (_, _) =>
                {
                    try { await server.RunAsync(); }
                    catch (OperationCanceledException) { }
                    catch (Exception error) { log.Write("Windows 主机启动失败：" + error.Message); window.ShowFailure(error.Message); }
                };
                try { application.Run(window); }
                finally { registration.Unregister(null); }
                Task.Run(() => server.DisposeAsync().AsTask()).GetAwaiter().GetResult();
                return 0;
            }
            finally
            {
                if (ownsMutex) { try { single.ReleaseMutex(); } catch { } }
            }
        }
        catch (Exception error)
        {
            if (arguments.Any(argument => argument.EndsWith("-probe", StringComparison.Ordinal))) File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "probe-error.log"), error.ToString());
            else System.Windows.MessageBox.Show(error.Message, "鹰锤互联");
            return 1;
        }
    }
    private static string StopEventName(int port) => "Local\\YingchuiWindowsHost-Stop-" + port;
    private static bool ReplaceExistingInstance(Mutex single, int port, HostLog log)
    {
        if (TryAcquire(single, TimeSpan.Zero)) return true;
        int currentPid = Environment.ProcessId;
        string processName;
        using (var current = Process.GetCurrentProcess()) processName = current.ProcessName;
        var peers = Process.GetProcessesByName(processName).Where(p => p.Id != currentPid).ToArray();
        try
        {
            if (peers.Length > 0)
            {
                log.Write($"检测到旧的 Windows 主机正在运行（{peers.Length} 个实例），正在通知其退出");
                if (EventWaitHandle.TryOpenExisting(StopEventName(port), out var stopEvent))
                {
                    using (stopEvent) stopEvent.Set();
                }
                var targetPids = new HashSet<uint>(peers.Select(p => unchecked((uint)p.Id)));
                uint closeMessage = unchecked((uint)(0x8000 + port));
                EnumWindows((hwnd, _) =>
                {
                    GetWindowThreadProcessId(hwnd, out var pid);
                    if (targetPids.Contains(pid)) PostMessage(hwnd, closeMessage, IntPtr.Zero, IntPtr.Zero);
                    return true;
                }, IntPtr.Zero);
            }
            if (TryAcquire(single, TimeSpan.FromSeconds(3)))
            {
                WaitForPeers(peers, 1000);
                log.Write("已替换旧的 Windows 主机实例");
                return true;
            }
            foreach (var peer in peers)
            {
                try { if (!peer.HasExited) peer.Kill(entireProcessTree: true); } catch { }
            }
            WaitForPeers(peers, 2000);
            if (TryAcquire(single, TimeSpan.FromSeconds(3)))
            {
                log.Write("旧的 Windows 主机未在超时内响应退出，已强制结束并接管");
                return true;
            }
            return false;
        }
        finally
        {
            foreach (var peer in peers) peer.Dispose();
        }
    }
    private static bool TryAcquire(Mutex mutex, TimeSpan timeout)
    {
        try { return mutex.WaitOne(timeout); }
        catch (AbandonedMutexException) { return true; }
    }
    private static void WaitForPeers(Process[] peers, int milliseconds)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        foreach (var peer in peers)
        {
            int remaining = (int)Math.Max(0, deadline - Environment.TickCount64);
            try { if (!peer.HasExited) peer.WaitForExit(remaining); } catch { }
        }
    }
    public static string Addresses => string.Join(" · ", NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))
        .Select(a => a.Address.ToString()).Distinct());
}
