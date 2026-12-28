using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using YingchuiWindowsHost.Hosting;

namespace YingchuiWindowsHost.Relay;

public sealed class RelayHostClient : IAsyncDisposable
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

    private readonly HostSettings settings;
    private readonly string hostID;
    private readonly string hostName;
    private readonly HostLog log;
    private readonly RelayIdentityStore store;
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<string, RelayDataSession> sessions = new();
    private readonly ConcurrentDictionary<int, RelayDataSession> sessionsByLocalPort = new();

    private Task? loopTask;
    private string hostSecret = "";
    private string remoteCode = "";
    private bool online;
    private string statusText = "中继未连接";

    public bool Online => online;
    public string RemoteCode => remoteCode;
    public string StatusText => statusText;
    public event Action? StateChanged;

    public RelayHostClient(HostSettings settings, string hostID, string hostName, HostLog log, string dataDirectory)
    {
        this.settings = settings;
        this.hostID = hostID.ToUpperInvariant();
        this.hostName = hostName;
        this.log = log;
        store = new RelayIdentityStore(dataDirectory);
    }

    public void Start()
    {
        if (!settings.RelayEnabled)
        {
            UpdateState(false, "", "中继已停用");
            return;
        }
        UpdateState(false, "", "正在连接中继");
        loopTask = RunLoopAsync(stop.Token);
    }

    public static string FormatRemoteCode(string code)
    {
        var cleaned = code.Trim().Replace("-", "").Replace(" ", "").ToUpperInvariant();
        return cleaned.Length == 8 ? $"{cleaned[..4]}-{cleaned[4..]}" : code;
    }

    public Action<byte[]>? GetVideoSink(IPEndPoint remoteEndPoint)
    {
        if (!IPAddress.IsLoopback(remoteEndPoint.Address)) return null;
        return sessionsByLocalPort.TryGetValue(remoteEndPoint.Port, out var session)
            ? session.SendVideoPacket
            : null;
    }

    public async Task RotateRemoteCodeAsync()
    {
        if (!settings.RelayEnabled || string.IsNullOrEmpty(hostSecret))
            throw new InvalidOperationException("中继尚未连接，无法刷新远程码");
        var uri = new Uri(new Uri(settings.RelayServer), "/api/interconnect/v1/hosts/rotate-code");
        using var req = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { host_id = hostID }), Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", hostSecret);
        using var res = await Http.SendAsync(req, stop.Token).ConfigureAwait(false);
        var body = await res.Content.ReadAsStringAsync(stop.Token).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode) throw new InvalidOperationException("刷新远程码失败：" + ExtractError(body, (int)res.StatusCode));
        using var doc = JsonDocument.Parse(body);
        var nextCode = doc.RootElement.GetProperty("remote_code").GetString() ?? "";
        if (string.IsNullOrWhiteSpace(nextCode)) throw new InvalidDataException("服务器未返回有效远程码");
        store.Save(new SavedRelayCredential(settings.RelayServer, hostSecret, nextCode));
        UpdateState(online, nextCode, online ? "中继在线" : statusText);
        log.Write("已刷新远程码：" + FormatRemoteCode(nextCode));
    }

    private async Task RunLoopAsync(CancellationToken token)
    {
        int attempt = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var wsPath = await RegisterAsync(token).ConfigureAwait(false);
                attempt = 0;
                await ConnectControlAsync(wsPath, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error)
            {
                UpdateState(false, remoteCode, "中继重连中");
                log.Write("中继连接异常：" + error.Message);
            }

            if (token.IsCancellationRequested) break;
            int delaySeconds = Math.Min(30, 2 << Math.Min(attempt, 4));
            attempt++;
            try { await Task.Delay(TimeSpan.FromSeconds(delaySeconds), token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task<string> RegisterAsync(CancellationToken token)
    {
        var saved = store.Load(settings.RelayServer);
        var existingSecret = saved?.HostSecret ?? "";
        var uri = new Uri(new Uri(settings.RelayServer), "/api/interconnect/v1/hosts/register");
        var payload = JsonSerializer.Serialize(new
        {
            host_id = hostID,
            name = hostName,
            platform = "windows",
            protocol_version = 9,
            minimum_protocol_version = 9
        });
        using var req = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(existingSecret))
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", existingSecret);

        using var res = await Http.SendAsync(req, token).ConfigureAwait(false);
        var body = await res.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
            throw new InvalidOperationException(ExtractError(body, (int)res.StatusCode));

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var issuedSecret = root.TryGetProperty("host_secret", out var secProp) && secProp.ValueKind == JsonValueKind.String
            ? secProp.GetString()
            : null;
        var finalSecret = !string.IsNullOrEmpty(issuedSecret) ? issuedSecret : existingSecret;
        var code = root.GetProperty("remote_code").GetString() ?? "";
        var wsPath = root.GetProperty("ws_path").GetString() ?? "/api/interconnect/v1/host/ws";
        if (string.IsNullOrEmpty(finalSecret) || string.IsNullOrEmpty(code))
            throw new InvalidDataException("中继注册响应缺少密钥或远程码");

        hostSecret = finalSecret;
        store.Save(new SavedRelayCredential(settings.RelayServer, finalSecret, code));
        UpdateState(false, code, "正在建立中继通道");
        return wsPath;
    }

    private async Task ConnectControlAsync(string wsPath, CancellationToken token)
    {
        var wsUri = BuildWebSocketUri(settings.RelayServer, wsPath);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + hostSecret);
        socket.Options.SetRequestHeader("X-Interconnect-Host-ID", hostID);
        socket.Options.SetRequestHeader("X-Interconnect-Host-Name", hostName);
        socket.Options.SetRequestHeader("X-Interconnect-Platform", "windows");
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(10));
            await socket.ConnectAsync(wsUri, connectTimeout.Token).ConfigureAwait(false);
        }

        UpdateState(true, remoteCode, "中继在线");
        log.Write("中继服务已上线，远程码 " + FormatRemoteCode(remoteCode));

        var buffer = new byte[4096];
        while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            int total = 0;
            ValueWebSocketReceiveResult result;
            do
            {
                if (total >= buffer.Length) throw new InvalidDataException("控制消息超过大小限制");
                result = await socket.ReceiveAsync(buffer.AsMemory(total, buffer.Length - total), token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) return;
                total += result.Count;
            } while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text || total == 0) continue;
            using var doc = JsonDocument.Parse(buffer.AsMemory(0, total));
            var type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (type == "open_session" && doc.RootElement.TryGetProperty("session_id", out var sidProp))
            {
                var sessionID = sidProp.GetString();
                if (!string.IsNullOrWhiteSpace(sessionID))
                {
                    OpenDataSession(sessionID);
                }
            }
        }
    }

    private void OpenDataSession(string sessionID)
    {
        if (sessions.Count >= 4 || sessions.ContainsKey(sessionID)) return;
        var wsUri = BuildWebSocketUri(
            settings.RelayServer,
            $"/api/interconnect/v1/session/ws?role=host&session_id={Uri.EscapeDataString(sessionID)}"
        );
        RelayDataSession? created = null;
        created = new RelayDataSession(
            sessionID,
            wsUri,
            hostSecret,
            settings.Port,
            log,
            localPort =>
            {
                if (created != null) sessionsByLocalPort[localPort] = created;
            },
            (closedID, localPort) =>
            {
                sessions.TryRemove(closedID, out _);
                if (localPort.HasValue) sessionsByLocalPort.TryRemove(localPort.Value, out _);
            }
        );
        if (sessions.TryAdd(sessionID, created))
        {
            created.Start(stop.Token);
        }
        else
        {
            _ = created.DisposeAsync();
        }
    }

    private static Uri BuildWebSocketUri(string baseURL, string pathAndQuery)
    {
        var baseUri = new Uri(baseURL);
        var builder = new UriBuilder(new Uri(baseUri, pathAndQuery))
        {
            Scheme = "wss",
            Port = baseUri.IsDefaultPort ? -1 : baseUri.Port
        };
        return builder.Uri;
    }

    private static string ExtractError(string body, int statusCode)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msg) &&
                msg.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(msg.GetString()))
            {
                return msg.GetString()!;
            }
        }
        catch { }
        return $"服务器返回状态 {statusCode}";
    }

    private void UpdateState(bool isOnline, string code, string status)
    {
        online = isOnline;
        remoteCode = code;
        statusText = status;
        StateChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        foreach (var pair in sessions.ToArray())
        {
            await pair.Value.DisposeAsync().ConfigureAwait(false);
        }
        if (loopTask != null)
        {
            try { await loopTask.ConfigureAwait(false); } catch { }
        }
        stop.Dispose();
    }
}
