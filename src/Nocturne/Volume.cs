using System.Globalization;

namespace Nocturne;

/// <param name="Level">0 to 100. PipeWire allows more, which is shown as 100.</param>
public sealed record VolumeState(int Level, bool Muted)
{
    /// <summary>Reads what wpctl prints, such as "Volume: 0.40 [MUTED]".</summary>
    public static VolumeState? Parse(string text)
    {
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts is ["Volume:", var level, ..] && double.TryParse(level, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? new((int)Math.Clamp(Math.Round(value * 100), 0, 100), parts.Contains("[MUTED]"))
            : null;
    }
}

/// <summary>The PC's own volume, that of the current sound output. Linux only, through PipeWire's wpctl.</summary>
public sealed class Volume
{
    private const string Output = "@DEFAULT_AUDIO_SINK@";

    public bool Available { get; } = OperatingSystem.IsLinux() && Shell.Exists("wpctl");
    /// <summary>Null while there is no sound output.</summary>
    public VolumeState? State { get; private set; }
    public event Action? Changed;

    public Task SetAsync(int level) => ChangeAsync("set-volume", Output, $"{level}%");
    public Task MuteAsync(bool mute) => ChangeAsync("set-mute", Output, mute ? "1" : "0");

    public async Task WatchAsync(CancellationToken ct)
    {
        while (Available)
        {
            await ReadAsync().ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        }
    }

    private async Task ChangeAsync(params string[] args)
    {
        await Shell.RunAsync("wpctl", args).ConfigureAwait(false);
        await ReadAsync().ConfigureAwait(false);
    }

    private async Task ReadAsync()
    {
        VolumeState? state = null;
        try { state = VolumeState.Parse(await Shell.ReadAsync("wpctl", "get-volume", Output).ConfigureAwait(false)); }
        catch (Exception e) when (e is InvalidOperationException or OperationCanceledException) { } // no sound output right now
        if (state == State) return;
        State = state;
        Changed?.Invoke();
    }
}
