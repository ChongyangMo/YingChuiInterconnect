using System.Net;
using YingchuiWindowsHost.Hosting;
using YingchuiWindowsHost.Input;
using YingchuiWindowsHost.Protocol;
using YingchuiWindowsHost.Display;
using YingchuiWindowsHost.Relay;

namespace YingchuiWindowsHost.Streaming;

public sealed class DesktopStream : IAsyncDisposable
{
    private readonly NativeCapture capture = new();
    private readonly VideoSender sender;
    private readonly RelayDataSession? relaySession;
    private Task? running;
    private bool configured, stopping;
    private bool awaitingRelayKeyFrame;
    private long lastRelayKeyFrameRequestTick;
    private byte[]? sps, pps;
    private readonly TaskCompletionSource firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Guid ID => sender.StreamID;
    public string? CaptureTargetID { get; private set; }
    public DesktopStream(IPAddress target, int port) { sender = new(target, port); relaySession = null; }
    public DesktopStream(RelayDataSession session) { sender = new(session.SendVideoFrame); relaySession = session; }
    public async Task StartAsync(WireMessage request, HostSettings settings, WindowsCursor cursor, WindowsInput input,
        Func<Dictionary<string, object?>, Task> send, HostLog log, CancellationToken token, string? windowLayoutStatus = null)
    {
        int width = Math.Min(request.Integer("width"), settings.MaxWidth);
        int height = Math.Min(request.Integer("height"), settings.MaxHeight);
        int fps = Math.Min(request.Integer("frameRate"), settings.MaxFrameRate);
        int bitrate = Math.Min(request.Integer("bitRate"), settings.MaxBitRate);
        if (relaySession != null)
        {
            // 公网中继控制分辨率与码率并保留 60 帧响应速度：静止时不发帧，操作时将采集等待压低至 16ms 内。
            width = Math.Min(width, 1920);
            height = Math.Min(height, 1080);
            bitrate = Math.Min(bitrate, 3_000_000);
            fps = Math.Min(fps, 60);
        }
        if (width < 2 || height < 2 || fps < 15 || bitrate < 1000000) throw new InvalidDataException("视频请求参数无效");
        if (request.Text("displayMode") == "extended") throw new InvalidDataException("Windows 当前版本仅支持控制本机桌面");
        var parameters = request.Json.GetProperty("videoCapabilities").EnumerateArray();
        if (!parameters.Any(p => p.GetProperty("codec").GetString() == "h264")) throw new InvalidDataException("iPad 未提供兼容的 H.264 解码能力");
        var target = CaptureTargets.Select(settings.Display, request.Text("captureDisplayID"));
        CaptureTargetID = target.ID;
        input.SetDisplay(target.Bounds, target.Displays);
        cursor.SetDisplay(target.Bounds, target.Displays);
        log.Write($"采集目标：{target.Title}，位置 {target.Bounds.X},{target.Bounds.Y}，桌面 {target.Bounds.Width}×{target.Bounds.Height}");
        running = capture.Start(settings, width, height, fps, bitrate, frame =>
        {
            var units = H264AccessUnit.Split(frame.AnnexB);
            foreach (var nal in units)
            {
                if ((nal[0] & 31) == 7) sps = nal;
                if ((nal[0] & 31) == 8) pps = nal;
            }
            if (!configured)
            {
                if (!frame.KeyFrame || sps == null || pps == null) { capture.RequestKeyFrame(); return; }
                var format = capture.CurrentFormat ?? throw new InvalidOperationException("采集格式尚未就绪");
                var config = WireMessage.Create("videoConfig", request.Id);
                config["streamID"] = ID; config["codec"] = "h264";
                config["width"] = format.Width; config["height"] = format.Height; config["frameRate"] = format.FrameRate;
                config["bitRate"] = bitrate; config["parameterSets"] = new[] { Convert.ToBase64String(sps), Convert.ToBase64String(pps) };
                config["videoKey"] = Convert.ToBase64String(sender.Key);
                config["displayState"] = new { mode = "mirror" };
                config["supportsCursor"] = true; config["cursorState"] = cursor.Snapshot(input.AcknowledgedInput, true);
                config["supportsVideoRepair"] = false;
                config["captureDisplays"] = CaptureTargets.Catalog();
                config["captureDisplayID"] = target.ID;
                config["windowLayoutStatus"] = windowLayoutStatus;
                send(config).GetAwaiter().GetResult();
                configured = true;
                log.Write("Windows 视频已就绪：" + format.Description);
            }
            // VideoToolbox 接收长度前缀的 NAL 单元，参数集通过加密控制通道配置。
            var pictures = units.Where(nal => (nal[0] & 31) is not (7 or 8 or 9)).ToArray();
            if (pictures.Length == 0) return;
            if (relaySession != null)
            {
                if (frame.KeyFrame)
                {
                    awaitingRelayKeyFrame = false;
                }
                else if (awaitingRelayKeyFrame || !relaySession.CanAcceptDeltaFrame())
                {
                    awaitingRelayKeyFrame = true;
                    long now = Environment.TickCount64;
                    if (now - lastRelayKeyFrameRequestTick >= 1500)
                    {
                        lastRelayKeyFrameRequestTick = now;
                        capture.RequestKeyFrame();
                    }
                    return;
                }
            }
            sender.Send(H264AccessUnit.ToAvcc(pictures), frame.CapturedAtMicroseconds, frame.KeyFrame);
            firstFrame.TrySetResult();
        }, log, target.CaptureDevices);
        _ = running.ContinueWith(task => { if (task.Exception != null) firstFrame.TrySetException(task.Exception.InnerExceptions); }, TaskScheduler.Default);
        await firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(8), token).ConfigureAwait(false);
    }
    public async Task ObserveAsync(Func<Exception, Task> failed)
    {
        try { if (running != null) await running.ConfigureAwait(false); }
        catch (Exception error) { if (!stopping) await failed(error).ConfigureAwait(false); }
    }
    public void RequestKeyFrame() => capture.RequestKeyFrame();
    public async ValueTask DisposeAsync()
    {
        stopping = true;
        try { await capture.DisposeAsync().ConfigureAwait(false); }
        finally { sender.Dispose(); }
    }
}
