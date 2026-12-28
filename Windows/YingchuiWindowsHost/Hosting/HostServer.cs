using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using YingchuiWindowsHost.Discovery;
using YingchuiWindowsHost.Relay;
using YingchuiWindowsHost.Security;

namespace YingchuiWindowsHost.Hosting;

public sealed class HostServer : IAsyncDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly HashSet<HostSession> sessions = [];
    private readonly object gate = new();
    private HostSession? controller;
    private ServiceAdvertisement? advertisement;
    private readonly Dictionary<string, (int Attempts, DateTimeOffset Since)> attempts = [];
    public HostSettings Settings { get; }
    public HostIdentity Identity { get; }
    public HostLog Log { get; }
    public Display.DesktopWindowTransfer WindowTransfer { get; }
    public Display.AutomaticWindowLayout WindowLayout { get; }
    public RelayHostClient Relay { get; }
    public string Name { get; } = System.Net.Dns.GetHostName() + " Windows";
    public string PairingCode { get; private set; } = RandomNumberGenerator.GetInt32(100000, 1000000).ToString();
    private DateTimeOffset codeCreated = DateTimeOffset.UtcNow;
    public event Action? StateChanged;
    public HostServer(HostSettings settings, HostIdentity identity, HostLog log)
    { Settings = settings; Identity = identity; Log = log; WindowTransfer = new(log, AppContext.BaseDirectory);
      WindowLayout = new(WindowTransfer, log);
      Relay = new(settings, identity.HostID, Name, log, AppContext.BaseDirectory);
      Relay.StateChanged += () => StateChanged?.Invoke();
      listener = new(settings.Bind, settings.Port); }
    public async Task RunAsync()
    {
        await WindowLayout.RecoverAsync();
        listener.Start(8);
        advertisement = new(Name, Identity.HostID, Settings.Port);
        await advertisement.Ready.WaitAsync(TimeSpan.FromSeconds(10), stop.Token);
        Relay.Start();
        Log.Write($"Windows 主机已启动，控制端口 {Settings.Port}，局域网与远程中继已就绪");
        while (!stop.IsCancellationRequested)
        {
            var client = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
            HostSession session;
            lock (gate)
            {
                if (sessions.Count >= 8) { client.Dispose(); continue; }
                session = new(this, client); sessions.Add(session);
            }
            _ = HandleAsync(session);
        }
    }
    private async Task HandleAsync(HostSession session)
    {
        try { await session.RunAsync(stop.Token).ConfigureAwait(false); }
        catch (Exception error) when (error is not OutOfMemoryException) { Log.Write("控制连接结束：" + error.Message); }
        finally { await session.DisposeAsync(); lock (gate) { sessions.Remove(session); if (controller == session) controller = null; } StateChanged?.Invoke(); }
    }
    public bool Claim(HostSession session)
    {
        HostSession? superseded = null;
        lock (gate)
        {
            if (controller != null && controller != session)
            {
                if (session.IsAuthorized && !string.IsNullOrEmpty(session.DeviceID) &&
                    string.Equals(controller.DeviceID, session.DeviceID, StringComparison.OrdinalIgnoreCase))
                {
                    superseded = controller;
                    controller = session;
                }
                else
                {
                    return false;
                }
            }
            else
            {
                controller = session;
            }
        }
        if (superseded != null)
        {
            Log.Write("同一可信设备已建立新连接，正在接管控制并结束旧会话");
            superseded.Close();
        }
        return true;
    }
    public bool IsController(HostSession session) { lock (gate) return controller == session; }
    public string? TryPair(string remoteAddress, string deviceID, string code)
    {
        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (attempts.TryGetValue(remoteAddress, out var value) && now - value.Since < TimeSpan.FromMinutes(1) && value.Attempts >= 5) return null;
            if (!attempts.TryGetValue(remoteAddress, out value) || now - value.Since >= TimeSpan.FromMinutes(1)) value = (0, now);
            if (attempts.Count > 128) attempts.Clear();
            attempts[remoteAddress] = (value.Attempts + 1, value.Since);
            if (now - codeCreated > TimeSpan.FromMinutes(5) || code != PairingCode) return null;
            var token = Identity.Pair(deviceID);
            PairingCode = RandomNumberGenerator.GetInt32(100000, 1000000).ToString(); codeCreated = now;
            StateChanged?.Invoke();
            return token;
        }
    }
    public void RefreshCode()
    { lock (gate) { PairingCode = RandomNumberGenerator.GetInt32(100000, 1000000).ToString(); codeCreated = DateTimeOffset.UtcNow; } StateChanged?.Invoke(); }
    public async Task RevokeAllAsync()
    {
        Identity.RevokeAll();
        HostSession[] current; lock (gate) current = sessions.ToArray();
        foreach (var session in current) session.Close();
        RefreshCode(); await Task.CompletedTask;
    }
    public RelayDataSession? GetRelaySession(IPEndPoint remoteEndPoint) => Relay.GetDataSession(remoteEndPoint);
    public async ValueTask DisposeAsync()
    {
        stop.Cancel(); listener.Stop(); advertisement?.Dispose();
        await Relay.DisposeAsync().ConfigureAwait(false);
        HostSession[] current; lock (gate) current = sessions.ToArray();
        foreach (var session in current) session.Close();
        await Task.WhenAll(current.Select(s => s.Completion)).ConfigureAwait(false);
        await WindowLayout.DisposeAsync().ConfigureAwait(false);
        stop.Dispose();
    }
}
