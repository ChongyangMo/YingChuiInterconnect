using System.Text.Json;
using YingchuiWindowsHost.Security;

namespace YingchuiWindowsHost.Relay;

public sealed record SavedRelayCredential(string ServerBaseURL, string HostSecret, string RemoteCode);

public sealed class RelayIdentityStore
{
    private readonly string path;
    private readonly object gate = new();
    private SavedRelayCredential? cached;

    public RelayIdentityStore(string directory)
    {
        path = Path.Combine(directory, "relay.dat");
        if (File.Exists(path))
        {
            cached = JsonSerializer.Deserialize<SavedRelayCredential>(ProtectedFile.Read(path));
        }
    }

    public SavedRelayCredential? Load(string serverBaseURL)
    {
        lock (gate)
        {
            if (cached == null) return null;
            if (!string.Equals(cached.ServerBaseURL, serverBaseURL, StringComparison.OrdinalIgnoreCase))
                return null;
            return cached;
        }
    }

    public void Save(SavedRelayCredential credential)
    {
        lock (gate)
        {
            ProtectedFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(credential));
            cached = credential;
        }
    }
}
