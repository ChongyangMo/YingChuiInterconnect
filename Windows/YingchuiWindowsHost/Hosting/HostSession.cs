using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using YingchuiWindowsHost.Input;
using YingchuiWindowsHost.Protocol;
using YingchuiWindowsHost.Streaming;

namespace YingchuiWindowsHost.Hosting;

public sealed partial class HostSession(HostServer host, TcpClient client) : IAsyncDisposable
{
    private readonly WindowsInput input = new();
    private readonly WindowsCursor cursor = new();
    private readonly SemaphoreSlim writing = new(1, 1);
    private readonly CancellationTokenSource closed = new();
    private readonly TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private SslStream? tls;
    private DesktopStream? stream;
    private string? deviceID;
    private bool authorized, disposed;
    private Task? cursorLoop;
    private CancellationTokenSource? cursorStop;
    public Task Completion => completed.Task;
    public string? DeviceID => deviceID;
    public bool IsAuthorized => authorized;
    private IPEndPoint RemoteEndPoint => (IPEndPoint)client.Client.RemoteEndPoint!;
    private IPAddress Address => RemoteEndPoint.Address;
    public async Task RunAsync(CancellationToken serverToken)
    {
        using var token = CancellationTokenSource.CreateLinkedTokenSource(serverToken, closed.Token);
        client.NoDelay = true;
        client.ReceiveTimeout = client.SendTimeout = 10000;
        tls = new SslStream(client.GetStream(), false);
        using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(token.Token))
        {
            handshake.CancelAfter(TimeSpan.FromSeconds(8));
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            { ServerCertificate = host.Identity.Certificate, EnabledSslProtocols = SslProtocols.Tls13,
                AllowRenegotiation = false, ClientCertificateRequired = false }, handshake.Token).ConfigureAwait(false);
        }
        using var read = CancellationTokenSource.CreateLinkedTokenSource(token.Token);
        read.CancelAfter(TimeSpan.FromSeconds(5));
        var hello = await WireCodec.ReadAsync(tls, read.Token).ConfigureAwait(false);
        if (hello.Kind != "hello" || !Guid.TryParse(hello.Text("deviceID"), out _)) throw new InvalidDataException("设备身份无效");
        deviceID = hello.RequiredText("deviceID");
        authorized = host.Identity.Authorize(deviceID, hello.Text("sessionToken"));
        var reply = WireMessage.Create("hello", hello.Id);
        reply["accepted"] = authorized; reply["deviceName"] = host.Name; reply["hostID"] = host.Identity.HostID;
        reply["supportsTouch"] = true; reply["supportsTouchHover"] = true; reply["hostPlatform"] = "windows";
        reply["supportsAudio"] = false; reply["supportsDisplayModes"] = false; reply["supportsAccountLink"] = false;
        if (authorized) AddCaptureDisplays(reply);
        await SendAsync(reply).ConfigureAwait(false);
        host.Log.Write(authorized ? "已验证可信 iPad 的加密连接" : "iPad 已建立加密连接，等待输入配对码");
        while (!token.IsCancellationRequested)
        {
            read.CancelAfter(TimeSpan.FromSeconds(20));
            var message = await WireCodec.ReadAsync(tls, read.Token).ConfigureAwait(false);
            try { await HandleAsync(message, token.Token).ConfigureAwait(false); }
            catch (Exception error) when (error is InvalidDataException or JsonException or FormatException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                host.Log.Write("控制请求被拒绝：" + error.Message);
                await ErrorAsync(message.Id, "invalid_control_message", error.Message).ConfigureAwait(false);
            }
        }
    }
    public async Task SendAsync(Dictionary<string, object?> message)
    {
        var bytes = WireCodec.Encode(message);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await writing.WaitAsync(timeout.Token).ConfigureAwait(false);
        try { if (tls == null) throw new IOException("控制连接尚未就绪"); await tls.WriteAsync(bytes, timeout.Token).ConfigureAwait(false); }
        finally { writing.Release(); }
    }
    private Task ErrorAsync(Guid id, string detail, string text)
    {
        var message = WireMessage.Create("error", id); message["detail"] = detail; message["errorMessage"] = text;
        return SendAsync(message);
    }
    private async Task HandleAsync(WireMessage message, CancellationToken token)
    {
        if (message.Kind == "ping") { await SendAsync(WireMessage.Create("pong", message.Id)); return; }
        if (message.Kind == "pairRequest")
        {
            if (message.Text("deviceID") != deviceID) throw new InvalidDataException("配对设备身份发生变化");
            string? credential = host.TryPair(Address.ToString(), deviceID!, message.RequiredText("pairingCode"));
            authorized = credential != null;
            var result = WireMessage.Create("pairResult", message.Id);
            result["accepted"] = authorized; result["sessionToken"] = credential;
            result["detail"] = authorized ? "paired" : "pairing_code_invalid";
            if (authorized) AddCaptureDisplays(result);
            await SendAsync(result); host.Log.Write(authorized ? "iPad 配对已保存" : "iPad 配对未通过"); return;
        }
        if (!authorized) { await ErrorAsync(message.Id, "pairing_required", "请先完成配对"); return; }
        if (!host.Claim(this)) { await ErrorAsync(message.Id, "controller_busy", "这台电脑正在被另一台设备控制"); return; }
        switch (message.Kind)
        {
            case "heartbeat": case "streamStats": break;
            case "streamStart":
                await StopStreamAsync();
                int port = message.Integer("videoPort");
                if (port is < 1 or > 65535) throw new InvalidDataException("视频端口无效");
                var relaySession = host.GetRelaySession(RemoteEndPoint);
                var candidate = relaySession != null ? new DesktopStream(relaySession) : new DesktopStream(Address, port);
                stream = candidate;
                try
                {
                    var target = Display.CaptureTargets.Select(host.Settings.Display, message.Text("captureDisplayID"));
                    await host.WindowLayout.SelectAsync(target.ID == "native", token);
                    await candidate.StartAsync(message, host.Settings, cursor, input, SendAsync, host.Log, token, host.WindowLayout.Status);
                    cursorStop = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
                    cursorLoop = SendCursorAsync(cursorStop.Token);
                    _ = candidate.ObserveAsync(async error =>
                    {
                        host.Log.Write("桌面视频停止：" + error.Message);
                        try { await ErrorAsync(message.Id, "stream_runtime_failed", error.Message); } catch { Close(); }
                    });
                }
                catch (Exception error)
                {
                    await StopStreamAsync();
                    host.WindowLayout.ReleaseAfterDelay();
                    await ErrorAsync(message.Id, "stream_runtime_failed", error.Message);
                }
                break;
            case "streamStop": await StopStreamAsync(); host.WindowLayout.ReleaseAfterDelay(); break;
            case "keyframeRequest":
                if (message.Text("streamID") == stream?.ID.ToString("D").ToUpperInvariant()
                    || Guid.TryParse(message.Text("streamID"), out var keyID) && keyID == stream?.ID) stream?.RequestKeyFrame();
                break;
            case "clipboardGet": case "clipboardSet":
                await ClipboardAsync(message); break;
            case "windowList": case "windowMove":
                await DesktopWindowsAsync(message, token); break;
            case "keyboardLanguage":
                string language = message.RequiredText("keyboardLanguage");
                if (language is not ("english" or "pinyin")) throw new InvalidDataException("不支持的输入法语言");
                try
                {
                    input.SetKeyboardLanguage(language);
                    host.Log.Write("Windows 输入法已切换：" + (language == "pinyin" ? "简体拼音" : "英文"));
                    var languageAck = WireMessage.Create("controlAck", message.Id);
                    languageAck["keyboardLanguage"] = language;
                    await SendAsync(languageAck);
                }
                catch (Exception error)
                {
                    host.Log.Write("Windows 输入法切换失败：" + error.Message);
                    await ErrorAsync(message.Id, "keyboard_language_failed", error.Message);
                }
                break;
            case "touchInput": case "pointerMove": case "mouseButton": case "scroll": case "textInput": case "keyPress":
                bool requiresStream = message.Kind == "touchInput" || message.Has("cursorInput");
                if (requiresStream || message.Has("streamID"))
                {
                    if (stream == null || !Guid.TryParse(message.Text("streamID"), out var streamID) || streamID != stream.ID)
                        throw new InvalidDataException("控制目标画面已变化");
                }
                input.Handle(message);
                var acknowledgement = WireMessage.Create("controlAck", message.Id);
                acknowledgement["sentAtMilliseconds"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                await SendAsync(acknowledgement);
                break;
            default: await ErrorAsync(message.Id, "unsupported_message", "Windows 主机不支持此功能"); break;
        }
    }
    private async Task SendCursorAsync(CancellationToken token)
    {
        bool isRelay = host.GetRelaySession(RemoteEndPoint) != null;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(isRelay ? 50 : 20));
        string? previous = null;
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                var state = cursor.Snapshot(input.ConfirmPosition(), false);
                string snapshot = JsonSerializer.Serialize(state);
                if (snapshot == previous) continue;
                previous = snapshot;
                var message = WireMessage.Create("cursorState"); message["streamID"] = stream?.ID; message["cursorState"] = state;
                await SendAsync(message).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { host.Log.Write("系统光标回传失败：" + error.Message); Close(); }
    }
    private void AddCaptureDisplays(Dictionary<string, object?> message)
    {
        message["captureDisplays"] = Display.CaptureTargets.Catalog();
        message["captureDisplayID"] = Display.CaptureTargets.Select(host.Settings.Display, null).ID;
        message["supportsWindowTransfer"] = Display.CaptureTargets.Enumerate().Any(target => target.ID == "native");
        message["automaticWindowLayout"] = true;
    }
    private async Task ClipboardAsync(WireMessage message)
    {
        string? value = null;
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (message.Kind == "clipboardSet")
            {
                string text = message.RequiredText("text");
                if (System.Text.Encoding.UTF8.GetByteCount(text) is 0 or > 65536) throw new InvalidDataException("剪贴板文字长度无效");
                System.Windows.Clipboard.SetText(text);
            }
            else
            {
                if (!System.Windows.Clipboard.ContainsText()) throw new InvalidDataException("Windows 剪贴板没有文字");
                value = System.Windows.Clipboard.GetText();
                if (System.Text.Encoding.UTF8.GetByteCount(value) > 65536) throw new InvalidDataException("剪贴板文字超过大小限制");
            }
        });
        var response = WireMessage.Create("clipboardResult", message.Id); response["accepted"] = true; response["text"] = value;
        await SendAsync(response);
    }
    private async Task StopStreamAsync()
    {
        cursorStop?.Cancel();
        if (cursorLoop != null) await cursorLoop.ConfigureAwait(false);
        cursorStop?.Dispose(); cursorStop = null; cursorLoop = null;
        var current = stream; stream = null;
        if (current != null) { try { await current.DisposeAsync().ConfigureAwait(false); } catch (Exception error) { host.Log.Write("视频资源释放：" + error.Message); } }
        input.ReleaseAll();
    }
    public void Close() { closed.Cancel(); client.Close(); }
    public async ValueTask DisposeAsync()
    {
        if (disposed) return; disposed = true;
        try { Close(); await StopStreamAsync(); if (host.IsController(this)) host.WindowLayout.ReleaseAfterDelay(); tls?.Dispose(); }
        finally { closed.Dispose(); writing.Dispose(); completed.TrySetResult(); }
    }
}
