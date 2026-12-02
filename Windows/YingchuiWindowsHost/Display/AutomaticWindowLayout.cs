using YingchuiWindowsHost.Hosting;

namespace YingchuiWindowsHost.Display;

public sealed class AutomaticWindowLayout(DesktopWindowTransfer windows, HostLog log) : IAsyncDisposable
{
    private readonly SemaphoreSlim policy = new(1, 1);
    private readonly CancellationTokenSource stop = new();
    private Task? watcher;
    private long generation;
    private volatile bool active;
    public string? Status { get; private set; }
    public async Task RecoverAsync()
    {
        var restored = await windows.RestoreAllAsync(CancellationToken.None);
        if (restored.Restored > 0 || restored.Failed > 0)
            log.Write($"启动时恢复窗口布局：已恢复 {restored.Restored}，待重试 {restored.Failed}");
        watcher = WatchAsync();
    }
    public async Task SelectAsync(bool native, CancellationToken token)
    {
        Interlocked.Increment(ref generation);
        await policy.WaitAsync(token);
        try
        {
            if (native)
            {
                if (active) return;
                var moved = await windows.BringAllAsync(false, token);
                active = true;
                Status = moved.Failed == 0 ? null : $"{moved.Failed} 个窗口暂时无法移入 iPad";
                log.Write($"进入 iPad 原生屏：自动移入 {moved.Moved} 个窗口，失败 {moved.Failed} 个");
            }
            else
            {
                active = false;
                var restored = await windows.RestoreAllAsync(token);
                Status = restored.Failed == 0 ? null : $"{restored.Failed} 个窗口尚未恢复原位置，请重新选择物理屏重试";
                if (restored.Restored > 0 || restored.Failed > 0)
                    log.Write($"返回物理屏：已恢复 {restored.Restored} 个窗口，待重试 {restored.Failed} 个");
            }
        }
        finally { policy.Release(); }
    }
    public void ReleaseAfterDelay()
    {
        long expected = Interlocked.Increment(ref generation);
        _ = RestoreAfterDelayAsync(expected);
    }
    private async Task RestoreAfterDelayAsync(long expected)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), stop.Token).ConfigureAwait(false);
            await policy.WaitAsync(stop.Token).ConfigureAwait(false);
            try
            {
                if (expected != Interlocked.Read(ref generation)) return;
                active = false;
                var restored = await windows.RestoreAllAsync(stop.Token).ConfigureAwait(false);
                if (restored.Restored > 0 || restored.Failed > 0)
                    log.Write($"连接结束后恢复窗口：已恢复 {restored.Restored}，待重试 {restored.Failed}");
            }
            finally { policy.Release(); }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error) { log.Write("窗口布局恢复失败，已保留恢复记录：" + error.Message); }
    }
    private async Task WatchAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(stop.Token).ConfigureAwait(false))
            {
                if (!active) continue;
                await policy.WaitAsync(stop.Token).ConfigureAwait(false);
                try
                {
                    if (!active) continue;
                    var moved = await windows.BringAllAsync(true, stop.Token).ConfigureAwait(false);
                    if (moved.Moved > 0 || moved.Failed > 0)
                        log.Write($"新窗口自动移入 iPad：成功 {moved.Moved}，失败 {moved.Failed}");
                }
                catch (Exception error) when (error is not OperationCanceledException) { log.Write("新窗口自动归拢失败：" + error.Message); }
                finally { policy.Release(); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel(); Interlocked.Increment(ref generation);
        if (watcher != null) await watcher.ConfigureAwait(false);
        await policy.WaitAsync().ConfigureAwait(false);
        try {
            active = false;
            var restored = await windows.RestoreAllAsync(CancellationToken.None).ConfigureAwait(false);
            if (restored.Restored > 0 || restored.Failed > 0)
                log.Write($"主机退出时恢复窗口：已恢复 {restored.Restored}，待重试 {restored.Failed}");
        }
        finally { policy.Release(); }
    }
}
