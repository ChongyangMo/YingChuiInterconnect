using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using YingchuiWindowsHost.Hosting;

namespace YingchuiWindowsHost.Relay;

public sealed class RelayDataSession : IAsyncDisposable
{
    public const byte KindControl = 2;
    public const byte KindVideo = 3;
    public const byte KindAudio = 4;
    public const byte KindPing = 5;
    public const byte KindPong = 6;
    private const int MaxFrameBytes = 65536 + 1;
    private const int MaxVideoQueuePackets = 512;

    private readonly string sessionID;
    private readonly Uri wsUri;
    private readonly string hostSecret;
    private readonly int localListenerPort;
    private readonly HostLog log;
    private readonly Action<int> onLocalPortBound;
    private readonly Action<string, int?> onClosed;

    private readonly ConcurrentQueue<byte[]> priorityQueue = new();
    private readonly ConcurrentQueue<byte[]> videoQueue = new();
    private readonly SemaphoreSlim sendSignal = new(0, 1);
    private int writeSignaled;

    private readonly CancellationTokenSource stop = new();
    private readonly ClientWebSocket socket = new();
    private TcpClient? localClient;
    private int? boundLocalPort;
    private int disposed;

    public RelayDataSession(
        string sessionID,
        Uri wsUri,
        string hostSecret,
        int localListenerPort,
        HostLog log,
        Action<int> onLocalPortBound,
        Action<string, int?> onClosed)
    {
        this.sessionID = sessionID;
        this.wsUri = wsUri;
        this.hostSecret = hostSecret;
        this.localListenerPort = localListenerPort;
        this.log = log;
        this.onLocalPortBound = onLocalPortBound;
        this.onClosed = onClosed;
    }

    public void Start(CancellationToken hostToken)
    {
        _ = RunAsync(hostToken);
    }

    public bool CanAcceptDeltaFrame() => videoQueue.Count < 200;

    public void SendVideoPacket(byte[] encryptedDatagram)
    {
        if (stop.IsCancellationRequested || encryptedDatagram.Length == 0 || encryptedDatagram.Length > 65536) return;
        var frame = new byte[1 + encryptedDatagram.Length];
        frame[0] = KindVideo;
        Buffer.BlockCopy(encryptedDatagram, 0, frame, 1, encryptedDatagram.Length);
        while (videoQueue.Count >= MaxVideoQueuePackets)
        {
            if (!videoQueue.TryDequeue(out _)) break;
        }
        videoQueue.Enqueue(frame);
        SignalWrite();
    }

    private void EnqueuePriority(byte[] frame)
    {
        if (stop.IsCancellationRequested) return;
        priorityQueue.Enqueue(frame);
        SignalWrite();
    }

    private void SignalWrite()
    {
        if (Interlocked.Exchange(ref writeSignaled, 1) == 0)
        {
            try { sendSignal.Release(); }
            catch (ObjectDisposedException) { }
            catch (SemaphoreFullException) { }
        }
    }

    private async Task RunAsync(CancellationToken hostToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(hostToken, stop.Token);
        var token = linked.Token;
        try
        {
            socket.Options.SetRequestHeader("Authorization", "Bearer " + hostSecret);
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                connectTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                await socket.ConnectAsync(wsUri, connectTimeout.Token).ConfigureAwait(false);
            }

            localClient = new TcpClient { NoDelay = true };
            await localClient.ConnectAsync(IPAddress.Loopback, localListenerPort, token).ConfigureAwait(false);
            if (localClient.Client.LocalEndPoint is IPEndPoint localEP)
            {
                boundLocalPort = localEP.Port;
                onLocalPortBound(localEP.Port);
            }
            var localStream = localClient.GetStream();
            log.Write("已建立中继数据会话，等待端到端 TLS 验证");

            var wsWriteTask = WebSocketWriteLoopAsync(token);
            var wsReadTask = WebSocketReadLoopAsync(localStream, token);
            var tcpReadTask = LocalTcpReadLoopAsync(localStream, token);

            var finished = await Task.WhenAny(wsWriteTask, wsReadTask, tcpReadTask).ConfigureAwait(false);
            if (finished.IsFaulted && finished.Exception?.InnerException != null)
            {
                throw finished.Exception.InnerException;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            log.Write("中继数据会话结束：" + error.Message);
        }
        finally
        {
            await DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task LocalTcpReadLoopAsync(NetworkStream localStream, CancellationToken token)
    {
        var buffer = new byte[16384];
        while (!token.IsCancellationRequested)
        {
            int read = await localStream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read <= 0) break;
            var frame = new byte[1 + read];
            frame[0] = KindControl;
            Buffer.BlockCopy(buffer, 0, frame, 1, read);
            EnqueuePriority(frame);
        }
    }

    private async Task WebSocketReadLoopAsync(NetworkStream localStream, CancellationToken token)
    {
        var buffer = new byte[MaxFrameBytes];
        while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            int total = 0;
            ValueWebSocketReceiveResult result;
            do
            {
                if (total >= buffer.Length) throw new InvalidDataException("中继帧超过大小限制");
                result = await socket.ReceiveAsync(buffer.AsMemory(total, buffer.Length - total), token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) return;
                total += result.Count;
            } while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Binary || total < 1) continue;
            byte kind = buffer[0];
            if (kind == KindControl)
            {
                if (total < 2) throw new InvalidDataException("中继控制帧为空");
                await localStream.WriteAsync(buffer.AsMemory(1, total - 1), token).ConfigureAwait(false);
            }
            else if (kind == KindPing)
            {
                var pong = new byte[total];
                Buffer.BlockCopy(buffer, 0, pong, 0, total);
                pong[0] = KindPong;
                EnqueuePriority(pong);
            }
            else if (kind == KindPong)
            {
                continue;
            }
            else
            {
                throw new InvalidDataException("中继主机收到不支持的帧类型");
            }
        }
    }

    private async Task WebSocketWriteLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            if (priorityQueue.TryDequeue(out var high))
            {
                await socket.SendAsync(high, WebSocketMessageType.Binary, true, token).ConfigureAwait(false);
                continue;
            }
            if (videoQueue.TryDequeue(out var video))
            {
                await socket.SendAsync(video, WebSocketMessageType.Binary, true, token).ConfigureAwait(false);
                continue;
            }
            Interlocked.Exchange(ref writeSignaled, 0);
            if (!priorityQueue.IsEmpty || !videoQueue.IsEmpty) continue;
            await sendSignal.WaitAsync(token).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        try { localClient?.Close(); localClient?.Dispose(); } catch { }
        try
        {
            if (socket.State == WebSocketState.Open)
            {
                using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "关闭", closeTimeout.Token).ConfigureAwait(false);
            }
        }
        catch { }
        socket.Dispose();
        sendSignal.Dispose();
        stop.Dispose();
        onClosed(sessionID, boundLocalPort);
    }
}
