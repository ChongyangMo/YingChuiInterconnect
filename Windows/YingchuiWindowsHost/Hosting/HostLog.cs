using System.Text;

namespace YingchuiWindowsHost.Hosting;

public sealed class HostLog(string directory)
{
    private readonly object gate = new();
    public event Action<string>? Changed;
    public void Write(string text)
    {
        var line = $"{DateTimeOffset.UtcNow:O} {text}";
        lock (gate)
        {
            var path = Path.Combine(directory, "host.log");
            if (File.Exists(path) && new FileInfo(path).Length > 4 * 1024 * 1024)
                File.Move(path, path + ".1", true);
            File.AppendAllText(path, line + "\n", Encoding.UTF8);
        }
        Changed?.Invoke(text);
    }
}
