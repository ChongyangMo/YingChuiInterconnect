using System.Text.Json;
using YingchuiWindowsHost.Hosting;
using YingchuiWindowsHost.Streaming;
using YingchuiWindowsHost.Display;

namespace YingchuiWindowsHost.Diagnostics;

public static class CaptureProbe
{
    public static async Task<int> RunAsync(HostSettings settings, HostLog log, string directory, CaptureTarget? target = null)
    {
        var capture = new NativeCapture();
        ulong frames = 0, bytes = 0;
        bool sps = false, pps = false, idr = false;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            int width = 2224, height = 1668;
            target ??= CaptureTargets.Select(settings.Display, null);
            var running = capture.Start(settings, width, height, 60, 16000000, frame =>
            {
                Interlocked.Increment(ref frames); Interlocked.Add(ref bytes, (ulong)frame.AnnexB.Length);
                foreach (var unit in H264AccessUnit.Split(frame.AnnexB))
                { sps |= (unit[0] & 31) == 7; pps |= (unit[0] & 31) == 8; idr |= (unit[0] & 31) == 5; }
                first.TrySetResult();
            }, log, target.CaptureDevices);
            _ = running.ContinueWith(task => { if (task.Exception != null) first.TrySetException(task.Exception.InnerExceptions); }, TaskScheduler.Default);
            await first.Task.WaitAsync(TimeSpan.FromSeconds(8));
            await Task.Delay(2000);
            capture.RequestKeyFrame();
            await Task.Delay(500);
            capture.Stop(); await running;
            var result = new { capturedAtUTC = DateTimeOffset.UtcNow, target = target.ID, displays = target.Displays,
                bounds = target.Bounds, format = capture.CurrentFormat, frames, bytes,
                h264SPS = sps, h264PPS = pps, h264IDR = idr, realDesktopCapture = true };
            File.WriteAllText(Path.Combine(directory, "capture-probe.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            return sps && pps && idr && frames > 0 ? 0 : 2;
        }
        catch (Exception error) { log.Write("真实桌面检查失败：" + error); return 1; }
        finally { try { await capture.DisposeAsync(); } catch (Exception error) { log.Write("检查资源释放：" + error.Message); } }
    }
}
