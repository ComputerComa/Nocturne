using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Nocturne;

/// <summary>
/// Who this PC is to Home Assistant, and which tokens it gave out. Tokens are kept as hashes, so the file
/// can't be used to connect. Deleting the folder unpairs everything.
/// </summary>
public sealed class LinkStore
{
    private const int MaxTokens = 10;
    private sealed record Data(string Id, string[] Tokens);

    private readonly string _path;
    private readonly Lock _gate = new();
    private Data _data;

    public string Id => _data.Id;
    public bool Paired => _data.Tokens.Length > 0;
    public X509Certificate2 Certificate { get; }

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "nocturne");

    public LinkStore(string folder)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _path = Path.Combine(folder, "home-assistant.json");
        var certificate = Path.Combine(folder, "certificate.pfx");
        if (!File.Exists(certificate)) Write(certificate, NewCertificate());
        Certificate = X509CertificateLoader.LoadPkcs12FromFile(certificate, null);
        _data = File.Exists(_path) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(_path))! : new(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), []);
        Save(_data);
    }

    public string NewToken()
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        lock (_gate) Save(_data with { Tokens = [.. _data.Tokens.TakeLast(MaxTokens - 1), Hash(token)] });
        return token;
    }

    public bool Knows(string token) => _data.Tokens.Contains(Hash(token));

    public void Forget(string token)
    {
        lock (_gate) Save(_data with { Tokens = [.. _data.Tokens.Where(t => t != Hash(token))] });
    }

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    private void Save(Data data)
    {
        Write(_path, JsonSerializer.SerializeToUtf8Bytes(data));
        _data = data;
    }

    /// <summary>Through a second file, so that a power cut can't leave half of one.</summary>
    private static void Write(string path, byte[] bytes)
    {
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var file = new FileStream(path + ".new", options))
        {
            file.Write(bytes);
            file.Flush(flushToDisk: true);
        }
        File.Move(path + ".new", path, overwrite: true);
    }

    /// <summary>Home Assistant remembers this exact certificate when it pairs, so nobody has to vouch for it.</summary>
    private static byte[] NewCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=NOCTURNE", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-1), DateTimeOffset.UtcNow.AddYears(50));
        return certificate.Export(X509ContentType.Pkcs12);
    }
}
