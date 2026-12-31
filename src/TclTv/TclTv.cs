using System.Diagnostics;
using System.IO.Ports;

namespace TclDisplay;

public enum TvInput { Android = 0, DisplayPort = 1, Hdmi1 = 2, Hdmi2 = 3 }

/// <summary>The TV gave no answer or a bad one, or the port could not be used.</summary>
public sealed class TvException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Controls a TCL TEN/TMN/TBN/TXQ display over RS232 (115200 8N1).
/// Codes are from TCL's RS232 Control List. Safe to call from several threads.
/// The port is held only while a command runs.
/// </summary>
public sealed class TclTv(string portName) : IDisposable
{
    private const byte End = 0xCF;
    private static readonly byte[] Send = Convert.FromHexString("FE0899A1B2C302FF");
    private static readonly byte[] Reply = Convert.FromHexString("FE0999A1B2C302FF");
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>How long to wait for the TV to answer one command.</summary>
    public TimeSpan ReplyTimeout { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>TCL says this is not supported on the T963 chassis; expect a TvException there.</summary>
    public Task PowerOnAsync(CancellationToken ct = default) => DoAsync(ct, 0x01, 0x00);
    public Task PowerOffAsync(CancellationToken ct = default) => DoAsync(ct, 0x01, 0x01);
    public Task BlankAndMuteAsync(CancellationToken ct = default) => DoAsync(ct, 0x01, 0x30);
    public Task UnblankAndUnmuteAsync(CancellationToken ct = default) => DoAsync(ct, 0x01, 0x31);
    public Task SetMuteAsync(bool mute, CancellationToken ct = default) =>
        DoAsync(ct, 0x01, 0x24, (byte)(mute ? 1 : 0));

    public Task SelectInputAsync(TvInput input, CancellationToken ct = default) => input switch
    {
        TvInput.Hdmi1 => DoAsync(ct, 0x01, 0x03),
        TvInput.Hdmi2 => DoAsync(ct, 0x01, 0x04),
        TvInput.Android => DoAsync(ct, 0x01, 0x05),
        _ => throw new ArgumentOutOfRangeException(nameof(input), "The TV has no command for this input."),
    };

    public Task SetVolumeAsync(int volume, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(volume);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(volume, 100);
        // TCL's notation implies decimal digits: 30 is byte 0x30, 100 is 01 00.
        return volume == 100
            ? DoAsync(ct, 0x01, 0x21, 0x01, 0x00)
            : DoAsync(ct, 0x01, 0x21, (byte)(volume / 10 * 16 + volume % 10));
    }

    public async Task<int> GetVolumeAsync(CancellationToken ct = default)
    {
        var data = await AskAsync(ct, 0x03, 0x02).ConfigureAwait(false);
        return int.TryParse(Convert.ToHexString(data), out var v) && v is >= 0 and <= 100 ? v : throw Bad(data);
    }

    public async Task<bool> GetMuteAsync(CancellationToken ct = default) =>
        await FlagAsync(ct, 0x03, 0x04).ConfigureAwait(false);

    public async Task<bool> GetScreenOnAsync(CancellationToken ct = default) =>
        !await FlagAsync(ct, 0x03, 0x01).ConfigureAwait(false);

    public async Task<TvInput> GetInputAsync(CancellationToken ct = default)
    {
        var data = await AskAsync(ct, 0x01, 0x0D).ConfigureAwait(false);
        return data.Length > 0 && data[0] <= 3 ? (TvInput)data[0] : throw Bad(data);
    }

    public void Dispose() => _gate.Dispose();

    private async Task<bool> FlagAsync(CancellationToken ct, params byte[] code)
    {
        var data = await AskAsync(ct, code).ConfigureAwait(false);
        return data is [0] ? false : data is [1] ? true : throw Bad(data);
    }

    private async Task DoAsync(CancellationToken ct, params byte[] code)
    {
        var data = await AskAsync(ct, code).ConfigureAwait(false);
        if (data is not [1]) throw Bad(data);
    }

    private static TvException Bad(byte[] data) => new($"Unexpected answer from the TV: {Convert.ToHexString(data)}");

    private async Task<byte[]> AskAsync(CancellationToken ct, params byte[] code)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Exchange(code, ct), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
        {
            throw new TvException($"Cannot use {portName}: {e.Message}", e);
        }
        finally
        {
            _gate.Release();
        }
    }

    private byte[] Exchange(byte[] code, CancellationToken ct)
    {
        using var port = new SerialPort(portName, 115200, Parity.None, 8, StopBits.One) { ReadTimeout = 150, WriteTimeout = 2000 };
        port.Open();
        port.DiscardInBuffer();
        byte[] frame = [.. Send, .. code, End];
        port.Write(frame, 0, frame.Length);

        // Data may itself contain CF, so a reply ends when the line goes quiet.
        byte[] head = [.. Reply, .. code.AsSpan(0, 2)];
        var raw = new List<byte>();
        var chunk = new byte[64];
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < ReplyTimeout)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var n = port.Read(chunk, 0, chunk.Length);
                raw.AddRange(chunk.AsSpan(0, n));
            }
            catch (TimeoutException)
            {
                var bytes = raw.ToArray();
                var at = bytes.AsSpan().IndexOf(head);
                if (at >= 0 && bytes.Length > at + head.Length && bytes[^1] == End)
                    return bytes[(at + head.Length)..^1];
            }
        }
        throw raw.Count == 0 ? new TvException("No answer from the TV.") : Bad(raw.ToArray());
    }
}
