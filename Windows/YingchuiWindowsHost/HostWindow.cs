using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using YingchuiWindowsHost.Hosting;
using YingchuiWindowsHost.Relay;

namespace YingchuiWindowsHost;

public sealed class HostWindow : Window
{
    private readonly TextBlock code = new(), relayCode = new(), status = new();
    private readonly System.Windows.Forms.NotifyIcon tray;
    private readonly System.Windows.Application application;
    private bool exiting;
    public HostWindow(HostServer server, System.Windows.Application application)
    {
        this.application = application;
        Title = "鹰锤互联 Windows"; Width = 480; Height = 390;
        ResizeMode = ResizeMode.CanMinimize; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(22, 25, 31)); Foreground = Brushes.White;
        var panel = new StackPanel { Margin = new Thickness(28) };
        panel.Children.Add(new TextBlock { Text = server.Name, FontSize = 22, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = Program.Addresses, Foreground = Brushes.LightGray, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
        code.Text = server.PairingCode; code.FontSize = 40; code.FontWeight = FontWeights.SemiBold;
        code.Margin = new Thickness(0, 14, 0, 12); panel.Children.Add(code);
        var row = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        var renew = new System.Windows.Controls.Button { Content = "刷新配对码", Padding = new Thickness(12, 5, 12, 5) };
        renew.Click += (_, _) => server.RefreshCode(); row.Children.Add(renew);
        var revoke = new System.Windows.Controls.Button { Content = "撤销配对", Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(12, 5, 12, 5) };
        revoke.Click += async (_, _) =>
        {
            try { await server.RevokeAllAsync(); status.Text = "配对已撤销"; }
            catch (Exception error) { status.Text = error.Message; }
        };
        row.Children.Add(revoke); panel.Children.Add(row);
        var relayRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        relayCode.Text = FormatRelayLabel(server); relayCode.FontSize = 16; relayCode.FontWeight = FontWeights.SemiBold;
        relayCode.Foreground = Brushes.LightGray; relayCode.VerticalAlignment = VerticalAlignment.Center;
        relayRow.Children.Add(relayCode);
        var copyRelay = new System.Windows.Controls.Button { Content = "复制", Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
        copyRelay.Click += (_, _) => { if (!string.IsNullOrEmpty(server.Relay.RemoteCode)) System.Windows.Clipboard.SetText(RelayHostClient.FormatRemoteCode(server.Relay.RemoteCode)); };
        relayRow.Children.Add(copyRelay);
        var rotateRelay = new System.Windows.Controls.Button { Content = "刷新远程码", Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3) };
        rotateRelay.Click += async (_, _) =>
        {
            try { await server.Relay.RotateRemoteCodeAsync(); }
            catch (Exception error) { status.Text = error.Message; }
        };
        relayRow.Children.Add(rotateRelay);
        panel.Children.Add(relayRow);
        status.Text = "正在启动"; status.Foreground = Brushes.LightGray; status.Margin = new Thickness(0, 14, 0, 0);
        status.TextWrapping = TextWrapping.Wrap; panel.Children.Add(status); Content = panel;
        server.StateChanged += () => Dispatcher.BeginInvoke(() =>
        {
            code.Text = server.PairingCode;
            relayCode.Text = FormatRelayLabel(server);
            relayCode.Foreground = server.Relay.Online ? Brushes.LightGreen : Brushes.LightGray;
        });
        var codeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(4) };
        codeTimer.Tick += (_, _) => server.RefreshCode(); codeTimer.Start();
        server.Log.Changed += text => Dispatcher.BeginInvoke(() => status.Text = text.Length <= 90 ? text : text[..90]);
        tray = new() { Icon = System.Drawing.SystemIcons.Application, Text = "鹰锤互联 Windows", Visible = true };
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("显示窗口", null, (_, _) => Dispatcher.Invoke(() => { Show(); WindowState = WindowState.Normal; Activate(); }));
        menu.Items.Add("退出", null, (_, _) => Dispatcher.Invoke(() => { exiting = true; Close(); application.Shutdown(); }));
        tray.ContextMenuStrip = menu;
        SourceInitialized += (_, _) =>
        {
            var source = System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            source.AddHook((IntPtr handle, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (message == 0x8000 + server.Settings.Port || message == 0x8000 + 7450) { handled = true; RequestExit(); }
                return IntPtr.Zero;
            });
        };
        tray.DoubleClick += (_, _) => Dispatcher.Invoke(() => { Show(); WindowState = WindowState.Normal; Activate(); });
        Closing += (_, eventArgs) => { if (!exiting) { eventArgs.Cancel = true; Hide(); } };
        Closed += (_, _) => { codeTimer.Stop(); tray.Dispose(); };
    }
    public void RequestExit() => Dispatcher.BeginInvoke(() => { if (exiting) return; exiting = true; Close(); application.Shutdown(); });
    public void ShowFailure(string message) => Dispatcher.Invoke(() => { status.Text = message; Show(); });
    private static string FormatRelayLabel(HostServer server) =>
        string.IsNullOrEmpty(server.Relay.RemoteCode)
            ? server.Relay.StatusText
            : RelayHostClient.FormatRemoteCode(server.Relay.RemoteCode);
}
