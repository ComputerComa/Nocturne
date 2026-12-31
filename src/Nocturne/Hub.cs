namespace Nocturne;

/// <summary>The one place that commands from the screen, Home Assistant and the command line go through.</summary>
public sealed class Hub(Config config, Tv tv, Media media, Desktop? desktop = null) : IDisposable
{
    public const string Home = "Home";
    public static readonly string[] PowerCommands = ["sleep", "restart", "shutdown"];

    private readonly CancellationTokenSource _stop = new();

    public Config Config => config;
    public AppRunner Apps { get; } = new(desktop);
    public Desktop? Desktop => desktop;
    public Tv Tv => tv;
    public Media Media => media;

    public event Action? QuitRequested;

    public string CurrentApp => Apps is { InFront: true, Running: { } app } && app.Id != "settings" ? app.Name : Home;

    public void Start()
    {
        media.WatchAsync(_stop.Token).Forget("media");
        if (config.HomeKey.Length > 0) desktop?.OnKey(config.HomeKey, () => ExecuteAsync("app", Home).Forget("home key"));
        if (!tv.Enabled) return;
        tv.PollAsync(_stop.Token).Forget("TV");
        if (!config.Tv.FollowPc) return;
        tv.OnAsync(TimeSpan.FromMinutes(1)).Forget("TV on at start");
        WatchForWakeAsync(_stop.Token).Forget("wake");
    }

    public Task OpenSettingsAsync() => config.Settings is { } settings ? Apps.LaunchAsync(settings) : Task.CompletedTask;

    /// <summary>Runs a command by name. Throws ArgumentException when it makes no sense.</summary>
    public async Task ExecuteAsync(string command, string value)
    {
        Log.Write($"command {command} {value}");
        switch (command)
        {
            case "app" when value == Home: await Apps.HomeAsync().ConfigureAwait(false); break;
            case "app": await Apps.LaunchAsync(Find(value)).ConfigureAwait(false); break;
            case "quit": QuitRequested?.Invoke(); break;
            case "stop": await Apps.StopAsync().ConfigureAwait(false); break;
            case "media": await media.SendAsync(value).ConfigureAwait(false); break;
            case "power": await PowerAsync(value).ConfigureAwait(false); break;
            case "tv_power" when value == "ON": await tv.OnAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false); break;
            case "tv_power" when value == "OFF": await tv.OffAsync().ConfigureAwait(false); break;
            case "tv_input": await tv.SetInputAsync(value).ConfigureAwait(false); break;
            case "tv_volume" when int.TryParse(value, out var volume) && volume is >= 0 and <= 100:
                await tv.SetVolumeAsync(volume).ConfigureAwait(false); break;
            case "tv_mute" when value is "ON" or "OFF": await tv.SetMuteAsync(value == "ON").ConfigureAwait(false); break;
            default: throw new ArgumentException($"can't run \"{command}\" with \"{value}\"");
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        tv.Dispose();
    }

    private AppEntry Find(string nameOrId) =>
        config.Apps.FirstOrDefault(a => a.Name == nameOrId || a.Id == nameOrId)
        ?? throw new ArgumentException($"no app called {nameOrId}");

    private async Task PowerAsync(string action)
    {
        var command = PowerCommand(action);
        await Apps.StopAsync().ConfigureAwait(false);
        // The TV stays on through a restart.
        if (action != "restart" && tv.Enabled && config.Tv.FollowPc)
        {
            try { await tv.OffAsync().ConfigureAwait(false); }
            catch (Exception e) { Log.Write($"TV off: {e.Message}"); }
        }
        await Shell.RunAsync(command[0], command[1..]).ConfigureAwait(false);
    }

    private static string[] PowerCommand(string action) => (action, OperatingSystem.IsWindows()) switch
    {
        ("sleep", false) => ["systemctl", "suspend"],
        ("restart", false) => ["systemctl", "reboot"],
        ("shutdown", false) => ["systemctl", "poweroff"],
        ("sleep", true) => ["rundll32.exe", "powrprof.dll,SetSuspendState", "0,1,0"],
        ("restart", true) => ["shutdown", "/r", "/t", "0"],
        ("shutdown", true) => ["shutdown", "/s", "/t", "0"],
        _ => throw new ArgumentException($"unknown power action {action}"),
    };

    /// <summary>Timers stand still during sleep, so a tick that comes far too late means the PC just woke.</summary>
    private async Task WatchForWakeAsync(CancellationToken ct)
    {
        var last = DateTime.UtcNow;
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            var now = DateTime.UtcNow;
            if (now - last > TimeSpan.FromSeconds(25)) tv.OnAsync(TimeSpan.FromMinutes(1)).Forget("TV on after wake");
            last = now;
        }
    }
}
