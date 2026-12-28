using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace YingchuiWindowsHost.Protocol;

public sealed class VideoSender : IDisposable
{
    private const int HeaderSize = 42, PayloadSize = 1130;
    private readonly Socket? socket;
    private readonly Action<IReadOnlyList<byte[]>, bool>? frameSink;
    private readonly ChaCha20Poly1305 cipher;
    private readonly byte[] streamBytes;
    private readonly byte[] noncePrefix = RandomNumberGenerator.GetBytes(4);
    private ulong nonceCounter;
    private uint frameID;
    public byte[] Key { get; } = RandomNumberGenerator.GetBytes(32);
    public Guid StreamID { get; } = Guid.NewGuid();
    public ulong Frames { get; private set; }
    public ulong Packets { get; private set; }
    public VideoSender(IPAddress address, int port)
    {
        socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp) { SendBufferSize = 1024 * 1024, SendTimeout = 1000 };
        socket.Connect(new IPEndPoint(address, port));
        cipher = new ChaCha20Poly1305(Key);
        streamBytes = StreamID.ToByteArray(bigEndian: true);
    }
    public VideoSender(Action<IReadOnlyList<byte[]>, bool> frameSink)
    {
        this.frameSink = frameSink ?? throw new ArgumentNullException(nameof(frameSink));
        cipher = new ChaCha20Poly1305(Key);
        streamBytes = StreamID.ToByteArray(bigEndian: true);
    }
    public void Send(byte[] accessUnit, ulong timestamp, bool keyFrame)
    {
        if (accessUnit.Length == 0 || accessUnit.Length > 4 * 1024 * 1024) throw new InvalidDataException("视频帧大小无效");
        int count = (accessUnit.Length + PayloadSize - 1) / PayloadSize;
        var id = ++frameID;
        List<byte[]>? batch = frameSink != null ? new List<byte[]>(count) : null;
        for (int index = 0; index < count; index++)
        {
            int length = Math.Min(PayloadSize, accessUnit.Length - index * PayloadSize);
            var plain = new byte[HeaderSize + length];
            BinaryPrimitives.WriteUInt32BigEndian(plain, 0x59435631);
            plain[4] = 1; plain[5] = keyFrame ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteUInt16BigEndian(plain.AsSpan(6), HeaderSize);
            streamBytes.CopyTo(plain, 8);
            BinaryPrimitives.WriteUInt32BigEndian(plain.AsSpan(24), id);
            BinaryPrimitives.WriteUInt16BigEndian(plain.AsSpan(28), (ushort)index);
            BinaryPrimitives.WriteUInt16BigEndian(plain.AsSpan(30), (ushort)count);
            BinaryPrimitives.WriteUInt64BigEndian(plain.AsSpan(32), timestamp);
            BinaryPrimitives.WriteUInt16BigEndian(plain.AsSpan(40), (ushort)length);
            accessUnit.AsSpan(index * PayloadSize, length).CopyTo(plain.AsSpan(HeaderSize));
            var wire = new byte[plain.Length + 28];
            noncePrefix.CopyTo(wire, 0);
            BinaryPrimitives.WriteUInt64BigEndian(wire.AsSpan(4), checked(++nonceCounter));
            cipher.Encrypt(wire.AsSpan(0, 12), plain, wire.AsSpan(12, plain.Length), wire.AsSpan(12 + plain.Length, 16));
            if (batch != null) batch.Add(wire);
            else socket!.Send(wire);
            Packets++;
        }
        if (batch != null) frameSink!(batch, keyFrame);
        Frames++;
    }
    public void Dispose() { cipher.Dispose(); socket?.Dispose(); CryptographicOperations.ZeroMemory(Key); }
}
