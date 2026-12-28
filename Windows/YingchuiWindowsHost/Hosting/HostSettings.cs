using System.Globalization;
using System.Net;

namespace YingchuiWindowsHost.Hosting;

public sealed record HostSettings(int Port, IPAddress Bind, int MaxWidth, int MaxHeight,
    int MaxFrameRate, int MaxBitRate, string Capture, string Encoder, string Display = "primary",
    bool RelayEnabled = true, string RelayServer = "https://link.intrying.com")
{
    public static HostSettings Load(string directory)
    {
        var path = Path.Combine(directory, "host.ini");
        if (!File.Exists(path)) File.Copy(Path.Combine(directory, "host.ini.example"), path);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string section = "";
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;
            if (line.StartsWith('[') && line.EndsWith(']')) { section = line[1..^1]; continue; }
            var split = line.IndexOf('=');
            if (split < 1) throw new InvalidDataException("主机配置格式无效");
            values.Add(section + "." + line[..split].Trim(), line[(split + 1)..].Trim());
        }
        int Number(string key, int minimum, int maximum)
        {
            if (!values.TryGetValue(key, out var text) || !int.TryParse(text, CultureInfo.InvariantCulture, out var value)
                || value < minimum || value > maximum) throw new InvalidDataException("主机配置无效：" + key);
            return value;
        }
        if (!IPAddress.TryParse(values.GetValueOrDefault("network.bind"), out var bind))
            throw new InvalidDataException("监听地址无效");
        var capture = values.GetValueOrDefault("video.capture", "auto");
        var encoder = values.GetValueOrDefault("video.encoder", "auto");
        var display = values.GetValueOrDefault("video.display", "primary");
        if (capture is not ("auto" or "dxgi" or "gdi") || encoder is not ("auto" or "hardware" or "software"))
            throw new InvalidDataException("采集或编码配置无效");
        if (display is not ("primary" or "native")) throw new InvalidDataException("显示屏配置无效");
        var relayEnabledRaw = values.GetValueOrDefault("relay.enabled", "true");
        if (!bool.TryParse(relayEnabledRaw, out var relayEnabled))
            throw new InvalidDataException("中继开关配置无效");
        var relayServer = values.GetValueOrDefault("relay.server", "https://link.intrying.com").Trim().TrimEnd('/');
        if (!Uri.TryCreate(relayServer, UriKind.Absolute, out var relayUri) || relayUri.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(relayUri.Host))
            throw new InvalidDataException("中继服务器地址无效，必须为合法 HTTPS 地址");
        return new(Number("network.port", 1024, 65535), bind, Number("video.max_width", 320, 7680),
            Number("video.max_height", 240, 4320), Number("video.max_frame_rate", 15, 120),
            Number("video.max_bit_rate", 1000000, 60000000), capture, encoder, display, relayEnabled, relayServer);
    }
}
