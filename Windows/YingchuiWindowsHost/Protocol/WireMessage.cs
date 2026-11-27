using System.Buffers.Binary;
using System.Text.Json;

namespace YingchuiWindowsHost.Protocol;

public sealed class WireMessage(JsonElement json)
{
    public const int Version = 9;
    public JsonElement Json { get; } = json;
    public Guid Id => Guid.Parse(RequiredText("id"));
    public string Kind => RequiredText("kind");
    public string? Text(string name) => Json.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetString() : null;
    public string RequiredText(string name) => Text(name) ?? throw new InvalidDataException("控制消息缺少字段：" + name);
    public int Integer(string name) => Json.GetProperty(name).GetInt32();
    public double Number(string name) => Json.GetProperty(name).GetDouble();
    public bool Boolean(string name) => Json.GetProperty(name).GetBoolean();
    public bool Has(string name) => Json.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;
    public static Dictionary<string, object?> Create(string kind, Guid? id = null) => new()
    {
        ["version"] = Version, ["minimumProtocolVersion"] = Version, ["id"] = id ?? Guid.NewGuid(),
        ["kind"] = kind, ["sentAtMilliseconds"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
    };
}

public static class WireCodec
{
    public const int MaximumFrameSize = 4194304;
    public static async Task<WireMessage> ReadAsync(Stream stream, CancellationToken token)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        var count = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (count is 0 or > MaximumFrameSize) throw new InvalidDataException("控制消息长度无效");
        var bytes = new byte[count];
        await stream.ReadExactlyAsync(bytes, token);
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24 });
        var message = new WireMessage(document.RootElement.Clone());
        if (message.Integer("version") != WireMessage.Version || message.Id == Guid.Empty || string.IsNullOrEmpty(message.Kind))
            throw new InvalidDataException("控制协议版本或消息编号无效");
        return message;
    }
    public static byte[] Encode(Dictionary<string, object?> message)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        if (body.Length > MaximumFrameSize) throw new InvalidDataException("控制消息超过大小限制");
        var result = new byte[body.Length + 4];
        BinaryPrimitives.WriteInt32BigEndian(result, body.Length);
        body.CopyTo(result, 4);
        return result;
    }
}
