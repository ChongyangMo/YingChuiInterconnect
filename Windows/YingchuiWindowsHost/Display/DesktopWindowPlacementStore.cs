using System.Runtime.InteropServices;
using System.Text.Json;
using YingchuiWindowsHost.Security;
using static YingchuiWindowsHost.Display.DesktopWindowApi;

namespace YingchuiWindowsHost.Display;

internal sealed class DesktopWindowPlacementStore(string directory)
{
    private readonly string path = Path.Combine(directory, "window-layout.dat");
    private static readonly JsonSerializerOptions options = new() { IncludeFields = true };
    public Dictionary<string, Placement> Load()
    {
        if (!File.Exists(path)) return [];
        var records = JsonSerializer.Deserialize<Dictionary<string, Placement>>(ProtectedFile.Read(path), options)
            ?? throw new InvalidDataException("窗口布局恢复记录损坏");
        if (records.Count > 256 || records.Any(record => record.Key.Length > 128 || record.Value.Size != Marshal.SizeOf<Placement>()))
            throw new InvalidDataException("窗口布局恢复记录无效");
        return records;
    }
    public void Save(Dictionary<string, Placement> records)
    {
        ProtectedFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(records, options));
    }
}
