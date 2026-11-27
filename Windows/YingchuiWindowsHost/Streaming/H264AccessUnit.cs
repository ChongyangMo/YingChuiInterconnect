using System.Buffers.Binary;

namespace YingchuiWindowsHost.Streaming;

public static class H264AccessUnit
{
    public static byte[][] Split(byte[] data)
    {
        var starts = new List<(int Prefix, int Payload)>();
        for (int i = 0; i + 3 <= data.Length; i++)
        {
            int prefix = data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 ? 3
                : i + 4 <= data.Length && data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 1 ? 4 : 0;
            if (prefix == 0) continue;
            starts.Add((i, i + prefix)); i += prefix - 1;
        }
        if (starts.Count == 0) throw new InvalidDataException("编码器未输出 H.264 Annex-B");
        return starts.Select((start, i) => data[start.Payload..(i + 1 < starts.Count ? starts[i + 1].Prefix : data.Length)])
            .Where(nal => nal.Length > 0).ToArray();
    }
    public static byte[] ToAvcc(byte[][] units)
    {
        var result = new byte[units.Sum(nal => 4 + nal.Length)];
        int offset = 0;
        foreach (var nal in units)
        {
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(offset), nal.Length);
            nal.CopyTo(result, offset + 4); offset += nal.Length + 4;
        }
        return result;
    }
}
