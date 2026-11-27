using System.Runtime.InteropServices;

namespace YingchuiWindowsHost.Discovery;

public sealed class ServiceAdvertisement : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate void Completed(uint status, IntPtr context, IntPtr instance);
    [StructLayout(LayoutKind.Sequential)] private struct Request
    {
        public uint Version, InterfaceIndex;
        public IntPtr Instance, Callback, Context, Credentials;
        public int Unicast;
    }
    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DnsServiceConstructInstance(
        string service, string host, IntPtr ipv4, IntPtr ipv6, ushort port, ushort priority, ushort weight,
        uint count, [In] string[] keys, [In] string[] values);
    [DllImport("dnsapi.dll")] private static extern uint DnsServiceRegister(IntPtr request, IntPtr cancel);
    [DllImport("dnsapi.dll")] private static extern uint DnsServiceDeRegister(IntPtr request, IntPtr cancel);
    [DllImport("dnsapi.dll")] private static extern void DnsServiceFreeInstance(IntPtr instance);
    private readonly Completed callback;
    private IntPtr request, instance;
    private bool disposed;
    private readonly TaskCompletionSource registered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ServiceAdvertisement(string name, string hostID, int port)
    {
        callback = (status, _, returned) =>
        {
            if (returned != IntPtr.Zero && returned != instance) DnsServiceFreeInstance(returned);
            if (status == 0) registered.TrySetResult();
            else registered.TrySetException(new IOException("局域网服务广播失败：" + status));
        };
        instance = DnsServiceConstructInstance(name.Replace('.', '-') + "._yingchui._tcp.local",
            System.Net.Dns.GetHostName() + ".local", IntPtr.Zero, IntPtr.Zero, (ushort)port, 0, 0, 4,
            ["host-id", "protocol", "minimum-protocol", "platform"], [hostID, "9", "9", "windows"]);
        if (instance == IntPtr.Zero) throw new IOException("无法创建局域网服务广播");
        var value = new Request { Version = 1, Instance = instance, Callback = Marshal.GetFunctionPointerForDelegate(callback) };
        request = Marshal.AllocHGlobal(Marshal.SizeOf<Request>());
        Marshal.StructureToPtr(value, request, false);
        uint result = DnsServiceRegister(request, IntPtr.Zero);
        if (result != 9506 && result != 0) { Dispose(); throw new IOException("启动局域网服务广播失败：" + result); }
        if (result == 0) registered.TrySetResult();
    }
    public Task Ready => registered.Task;
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (request != IntPtr.Zero)
        {
            // 注册请求在主机整个生命周期内保留；注销回调返回后再回收。
            _ = UnregisterAsync();
        }
    }
    private async Task UnregisterAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Completed deregistered = (_, _, returned) =>
        { if (returned != IntPtr.Zero && returned != instance) DnsServiceFreeInstance(returned); completion.TrySetResult(); };
        var value = Marshal.PtrToStructure<Request>(request);
        value.Callback = Marshal.GetFunctionPointerForDelegate(deregistered);
        Marshal.StructureToPtr(value, request, false);
        uint result = DnsServiceDeRegister(request, IntPtr.Zero);
        if (result == 9506) await completion.Task.ConfigureAwait(false);
        Marshal.FreeHGlobal(request); DnsServiceFreeInstance(instance);
        request = instance = IntPtr.Zero;
        GC.KeepAlive(deregistered); GC.KeepAlive(callback);
    }
}
