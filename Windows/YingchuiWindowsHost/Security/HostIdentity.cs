using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace YingchuiWindowsHost.Security;

public sealed class HostIdentity : IDisposable
{
    private sealed record SavedIdentity(string HostID, byte[] Certificate, Dictionary<string, string> Devices);
    private readonly string path;
    private SavedIdentity saved;
    private readonly object gate = new();
    public X509Certificate2 Certificate { get; }
    public string HostID => saved.HostID;
    public HostIdentity(string directory)
    {
        path = Path.Combine(directory, "identity.dat");
        if (File.Exists(path)) saved = JsonSerializer.Deserialize<SavedIdentity>(ProtectedFile.Read(path))
            ?? throw new InvalidDataException("主机安全身份损坏");
        else
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=Yingchui Windows Host", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
            saved = new(Guid.NewGuid().ToString("D").ToUpperInvariant(), certificate.Export(X509ContentType.Pfx), []);
            Save();
        }
        if (!Guid.TryParse(saved.HostID, out _)) throw new InvalidDataException("主机编号无效");
        // Windows Schannel 需要可由系统密钥提供程序访问的私钥，不能使用仅驻内存的临时密钥模式。
        Certificate = X509CertificateLoader.LoadPkcs12(saved.Certificate, null, X509KeyStorageFlags.DefaultKeySet);
    }
    private void Save() => ProtectedFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(saved));
    public bool Authorize(string deviceID, string? token)
    {
        lock (gate)
        {
            if (token is null || !saved.Devices.TryGetValue(deviceID, out var expected)) return false;
            try { return CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(token), Convert.FromBase64String(expected)); }
            catch (FormatException) { return false; }
        }
    }
    public string Pair(string deviceID)
    {
        lock (gate)
        {
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            var devices = new Dictionary<string, string>(saved.Devices) { [deviceID] = token };
            var previous = saved;
            saved = saved with { Devices = devices };
            try { Save(); } catch { saved = previous; throw; }
            return token;
        }
    }
    public void RevokeAll()
    {
        lock (gate)
        {
            var previous = saved; saved = saved with { Devices = [] };
            try { Save(); } catch { saved = previous; throw; }
        }
    }
    public void Dispose() => Certificate.Dispose();
}
