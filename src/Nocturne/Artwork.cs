using System.Security.Cryptography;

namespace Nocturne;

/// <param name="Id">Changes with the picture.</param>
public sealed record Picture(string Id, string Type, byte[] Bytes);

/// <summary>
/// Loads the cover of what is playing. Home Assistant gets the picture, not its address, because the address
/// often works on this PC only or holds an access token.
/// </summary>
public sealed class Artwork
{
    private const int MaxBytes = 5_000_000;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = MaxBytes };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Media _media;
    private string _url = "";

    public Picture? Current { get; private set; }
    public event Action? Changed;

    public Artwork(Media media)
    {
        _media = media;
        media.Changed += () => UpdateAsync().Forget("artwork");
    }

    private async Task UpdateAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var url = _media.State.ArtUrl; // read inside the gate, so the newest track wins
            if (url == _url) return;
            _url = url;
            Picture? picture = null;
            try { picture = Read(await LoadAsync(url).ConfigureAwait(false)); }
            // Only the kind of error: the message can repeat the address.
            catch (Exception e) { Log.Write($"artwork: {e.GetType().Name}"); }
            if (picture?.Id == Current?.Id) return;
            Current = picture;
            Changed?.Invoke();
        }
        finally { _gate.Release(); }
    }

    private static async Task<byte[]> LoadAsync(string url)
    {
        if (url.StartsWith("data:", StringComparison.Ordinal))
            return url.IndexOf(";base64,", StringComparison.Ordinal) is > 0 and var at ? Convert.FromBase64String(url[(at + 8)..]) : [];
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return [];
        if (uri.Scheme is "http" or "https") return await Http.GetByteArrayAsync(uri).ConfigureAwait(false);
        return uri.IsFile && new FileInfo(uri.LocalPath) is { Exists: true, Length: <= MaxBytes } file
            ? await File.ReadAllBytesAsync(file.FullName).ConfigureAwait(false) : [];
    }

    /// <summary>Null when the bytes are not a picture that browsers show.</summary>
    public static Picture? Read(byte[] bytes)
    {
        var type = bytes.AsSpan() switch
        {
            [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
            [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => "image/png",
            [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => "image/webp",
            _ => null,
        };
        return type is null || bytes.Length > MaxBytes ? null : new(Convert.ToHexStringLower(SHA256.HashData(bytes))[..16], type, bytes);
    }
}
