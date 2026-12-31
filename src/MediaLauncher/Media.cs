using System.Diagnostics;

namespace MediaLauncher;

public sealed record MediaState(string Status, string Artist, string Title)
{
    public static readonly MediaState Idle = new("idle", "", "");

    /// <summary>Reads one line written by playerctl in <see cref="Media.Format"/>.</summary>
    public static MediaState Parse(string line)
    {
        var parts = line.Split('\t', 3);
        return parts is [var status, var artist, var title] && status is "Playing" or "Paused"
            ? new(line.Split('\t')[0].ToLowerInvariant(), artist, title)
            : Idle;
    }
}

/// <summary>What is playing in any app, and its play, pause and skip controls. Linux only, through playerctl.</summary>
public sealed class Media
{
    public const string Format = "{{status}}\t{{artist}}\t{{title}}";

    public bool Available { get; } = OperatingSystem.IsLinux() && Shell.Exists("playerctl");
    public MediaState State { get; private set; } = MediaState.Idle;
    public event Action? Changed;

    public Task SendAsync(string command) => command is "play-pause" or "next" or "previous"
        ? Shell.RunAsync("playerctl", command)
        : throw new ArgumentException($"unknown media command {command}");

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
                    Set(MediaState.Parse(line));
            }
            finally { if (!process.HasExited) process.Kill(); }
            Set(MediaState.Idle);
            await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        }
    }

    private void Set(MediaState state)
    {
        if (state == State) return;
        State = state;
        Changed?.Invoke();
    }
}
