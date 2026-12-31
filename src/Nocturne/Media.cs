using System.Diagnostics;
using System.Globalization;

namespace Nocturne;

/// <param name="Position">Seconds into the track at the moment <paramref name="At"/>.</param>
/// <param name="ArtUrl">For this program only. It can hold a server's access token, so it is never logged or sent.</param>
public sealed record MediaState(string Status, string Artist, string Title, string Album = "",
    double? Duration = null, double? Position = null, DateTimeOffset At = default, string ArtUrl = "", string Player = "")
{
    public static readonly MediaState Idle = new("idle", "", "");

    /// <summary>Reads one line written by playerctl in <see cref="Media.Format"/>.</summary>
    public static MediaState Parse(string line, DateTimeOffset at)
    {
        var parts = line.Split('\t', 8);
        return parts is [("Playing" or "Paused") and var status, var player, var length, var position, var art, var artist, var album, var title]
            ? new(status.ToLowerInvariant(), artist, title, album, Seconds(length), Seconds(position), at, art, player)
            : Idle;
    }

    /// <summary>Whether other than time passing at normal speed something happened since an earlier state.</summary>
    public bool DiffersFrom(MediaState old)
    {
        if (this with { Position = null, At = default } != old with { Position = null, At = default }) return true;
        if (Position is not { } now || old.Position is not { } then) return Position != old.Position;
        var expected = then + (Status == "playing" ? (At - old.At).TotalSeconds : 0);
        return Math.Abs(now - expected) > 2;
    }

    private static double? Seconds(string microseconds) =>
        long.TryParse(microseconds, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value >= 0 ? value / 1e6 : null;
}

/// <summary>What is playing in any app, and its play, pause, skip and seek controls. Linux only, through playerctl.</summary>
public sealed class Media
{
    // With the position in it, playerctl writes a line every second while something plays.
    public const string Format =
        "{{status}}\t{{playerInstance}}\t{{mpris:length}}\t{{position}}\t{{mpris:artUrl}}\t{{artist}}\t{{album}}\t{{title}}";

    public bool Available { get; } = OperatingSystem.IsLinux() && Shell.Exists("playerctl");
    public MediaState State { get; private set; } = MediaState.Idle;
    public event Action? Changed;

    public Task SendAsync(string command) => command is "play-pause" or "play" or "pause" or "next" or "previous"
        ? ControlAsync(command)
        : throw new ArgumentException($"unknown media command {command}");

    public Task SeekAsync(double seconds) => ControlAsync("position", seconds.ToString("0.###", CultureInfo.InvariantCulture));

    // Without a name playerctl picks the first player it finds, which may not be the one that is shown.
    private Task ControlAsync(params string[] args) =>
        Shell.RunAsync("playerctl", State.Player is { Length: > 0 } player ? ["--player", player, .. args] : args);

    public async Task WatchAsync(CancellationToken ct)
    {
        while (Available)
        {
            using var process = Process.Start(new ProcessStartInfo("playerctl", ["--follow", "metadata", "--format", Format])
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            process.ErrorDataReceived += (_, _) => { };
            process.BeginErrorReadLine();
            try
            {
                while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                    Set(MediaState.Parse(line, DateTimeOffset.UtcNow));
            }
            finally { if (!process.HasExited) process.Kill(); }
            Set(MediaState.Idle);
            await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        }
    }

    private void Set(MediaState state)
    {
        if (!state.DiffersFrom(State)) return;
        State = state;
        Changed?.Invoke();
    }
}
