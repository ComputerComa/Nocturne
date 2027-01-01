using System.Security.Cryptography;
using System.Text;

namespace Nocturne;

/// <summary>A code on the TV that lets one Home Assistant in. It works for a few minutes and a few tries.</summary>
public sealed class Pairing(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private const int MaxTries = 5;

    private readonly Lock _gate = new();
    private string? _code;
    private DateTimeOffset _ends;
    private int _tries;

    public string? Code { get { lock (_gate) return Open ? _code : null; } }

    private bool Open => _code is not null && time.GetUtcNow() < _ends && _tries < MaxTries;

    public void Start()
    {
        lock (_gate) (_code, _ends, _tries) = (RandomNumberGenerator.GetInt32(1_000_000).ToString("D6"), time.GetUtcNow() + Lifetime, 0);
    }

    public void Stop() { lock (_gate) _code = null; }

    /// <summary>Null if the code was right, which also uses it up. Otherwise the error for the other side.</summary>
    public string? Try(string code)
    {
        lock (_gate)
        {
            if (!Open) return "pairing_closed";
            _tries++;
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(_code!))) return "wrong_code";
            _code = null;
            return null;
        }
    }
}
