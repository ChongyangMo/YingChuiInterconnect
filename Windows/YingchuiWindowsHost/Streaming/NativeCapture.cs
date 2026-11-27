using System.Runtime.InteropServices;
using YingchuiWindowsHost.Hosting;

namespace YingchuiWindowsHost.Streaming;

public sealed record CaptureFormat(int Width, int Height, int FrameRate, string Description);
public sealed record EncodedFrame(byte[] AnnexB, ulong CapturedAtMicroseconds, bool KeyFrame);

public sealed class NativeCapture : IAsyncDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Configured(int width, int height, int fps, IntPtr text);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Output(IntPtr bytes, int count, ulong time, int keyframe);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void NativeLog(IntPtr text);
    [DllImport("YingchuiCapture", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr yc_capture_create();
    [DllImport("YingchuiCapture", CallingConvention = CallingConvention.Cdecl)] private static extern void yc_capture_stop(IntPtr state);
    [DllImport("YingchuiCapture", CallingConvention = CallingConvention.Cdecl)] private static extern void yc_capture_destroy(IntPtr state);
    [DllImport("YingchuiCapture", CallingConvention = CallingConvention.Cdecl)] private static extern void yc_capture_keyframe(IntPtr state);
    [DllImport("YingchuiCapture", CallingConvention = CallingConvention.Cdecl)] private static extern int yc_capture_run(IntPtr state,
        int width, int height, int fps, int bitrate, int capture, int encoder,
        [MarshalAs(UnmanagedType.LPWStr)] string display, Configured configured, Output output, NativeLog log);
    private readonly IntPtr handle = yc_capture_create();
    private Task? worker;
    private bool disposed;
    private readonly object gate = new();
    public TaskCompletionSource<CaptureFormat> Format { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public CaptureFormat? CurrentFormat { get; private set; }
    public Task Start(HostSettings settings, int width, int height, int fps, int bitrate, Action<EncodedFrame> onFrame, HostLog log, string display = "")
    {
        if (worker != null) throw new InvalidOperationException("采集会话已启动");
        worker = Task.Factory.StartNew(() =>
        {
            var counter = System.Diagnostics.Stopwatch.GetTimestamp();
            long counterMicros = counter / System.Diagnostics.Stopwatch.Frequency * 1000000
                + counter % System.Diagnostics.Stopwatch.Frequency * 1000000 / System.Diagnostics.Stopwatch.Frequency;
            long epochOffset = (DateTimeOffset.UtcNow.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10 - counterMicros;
            Exception? callbackError = null;
            Configured configured = (w, h, rate, text) =>
            {
                CurrentFormat = new(w, h, rate, Marshal.PtrToStringUTF8(text) ?? "");
                Format.TrySetResult(CurrentFormat);
            };
            Output output = (bytes, count, timestamp, keyframe) =>
            {
                try
                {
                    if (count <= 0 || count > 4 * 1024 * 1024) throw new InvalidDataException("编码帧长度无效");
                    var data = new byte[count]; Marshal.Copy(bytes, data, 0, count);
                    onFrame(new(data, checked((ulong)((long)timestamp + epochOffset)), keyframe != 0));
                    return 1;
                }
                catch (Exception error) { callbackError = error; return 0; }
            };
            NativeLog nativeLog = text => { try { log.Write(Marshal.PtrToStringUTF8(text) ?? "视频日志为空"); } catch { } };
            var result = yc_capture_run(handle, width, height, fps, bitrate,
                settings.Capture == "dxgi" ? 1 : settings.Capture == "gdi" ? 2 : 0,
                settings.Encoder == "hardware" ? 1 : settings.Encoder == "software" ? 2 : 0,
                display, configured, output, nativeLog);
            GC.KeepAlive(configured); GC.KeepAlive(output); GC.KeepAlive(nativeLog);
            if (callbackError != null) throw new IOException("视频交付失败", callbackError);
            if (result != 0) throw new IOException("桌面视频链路停止，错误码：" + result);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        _ = worker.ContinueWith(task => { if (task.Exception != null) Format.TrySetException(task.Exception.InnerExceptions); }, TaskScheduler.Default);
        return worker;
    }
    public void RequestKeyFrame() { lock (gate) { if (!disposed) yc_capture_keyframe(handle); } }
    public void Stop() { lock (gate) { if (!disposed) yc_capture_stop(handle); } }
    public async ValueTask DisposeAsync()
    {
        Stop();
        try { if (worker != null) await worker.ConfigureAwait(false); }
        finally { lock (gate) { if (!disposed) { disposed = true; yc_capture_destroy(handle); } } }
    }
}
