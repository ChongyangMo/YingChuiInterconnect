using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using YingchuiWindowsHost.Hosting;
using YingchuiWindowsHost.Security;

namespace YingchuiWindowsHost;

public static class Program
{
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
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
            if (!created) { System.Windows.MessageBox.Show("Windows 主机已在运行，请从托盘打开。", "鹰锤互联"); return 0; }
            using var identity = new HostIdentity(directory);
            var server = new HostServer(settings, identity, log);
            var application = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var window = new HostWindow(server, application);
            application.Startup += async (_, _) =>
            {
                try { await server.RunAsync(); }
                catch (OperationCanceledException) { }
                catch (Exception error) { log.Write("Windows 主机启动失败：" + error.Message); window.ShowFailure(error.Message); }
            };
            application.Run(window);
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception error)
        {
            if (arguments.Any(argument => argument.EndsWith("-probe", StringComparison.Ordinal))) File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "probe-error.log"), error.ToString());
            else System.Windows.MessageBox.Show(error.Message, "鹰锤互联");
            return 1;
        }
    }
    public static string Addresses => string.Join(" · ", NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))
        .Select(a => a.Address.ToString()).Distinct());
}
