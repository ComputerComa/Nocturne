using System.Globalization;
using System.Text.Json.Nodes;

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
    public Volume Volume { get; } = new();
    public Artwork Artwork { get; } = new(media);

    public event Action? QuitRequested;

    public string CurrentApp => Apps is { InFront: true, Running: { } app } && app.Id != "settings" ? app.Name : Home;

    /// <summary>What Home Assistant may do to the PC.</summary>
    public string[] PowerActions => !config.RemotePower ? [] : config.Sleep ? PowerCommands : [.. PowerCommands.Where(p => p != "sleep")];

    public void Start()
    {
        media.WatchAsync(_stop.Token).Forget("media");
        Volume.WatchAsync(_stop.Token).Forget("volume");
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
            case "seek" when double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds):
                await media.SeekAsync(seconds).ConfigureAwait(false); break;
            case "volume" when int.TryParse(value, out var level) && level is >= 0 and <= 100:
                await Volume.SetAsync(level).ConfigureAwait(false); break;
            case "mute" when value is "ON" or "OFF": await Volume.MuteAsync(value == "ON").ConfigureAwait(false); break;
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

    /// <summary>All that the Home Assistant plugin shows, except the artwork itself.</summary>
    public JsonObject Snapshot(Picture? art)
    {
        var state = media.State;
        return new()
        {
            ["app"] = CurrentApp,
            ["apps"] = new JsonArray([Home, .. config.Apps.Select(a => (JsonNode)a.Name)]),
            ["media"] = !media.Available ? null : new JsonObject
            {
                ["status"] = state.Status, ["title"] = state.Title, ["artist"] = state.Artist, ["album"] = state.Album,
                ["duration"] = state.Duration, ["position"] = state.Position,
                ["position_at"] = state.Position is null ? null : state.At.ToUnixTimeMilliseconds() / 1000.0,
                ["art"] = art?.Id, ["art_type"] = art?.Type,
            },
            ["volume"] = Volume.State is not { } volume ? null
                : new JsonObject { ["level"] = volume.Level, ["muted"] = volume.Muted },
            ["power"] = new JsonArray([.. PowerActions.Select(p => (JsonNode)p)]),
            ["tv"] = !tv.Enabled ? null : new JsonObject
            {
                ["available"] = tv.State.Available, ["on"] = tv.State.On, ["muted"] = tv.State.Muted,
                ["volume"] = tv.State.Volume, ["input"] = tv.State.Input, ["inputs"] = new JsonArray([.. Tv.Inputs.Select(i => (JsonNode)i)]),
            },
        };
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
        try { await Shell.RunAsync(command[0], command[1..]).ConfigureAwait(false); }
        catch (Exception e)
        {
            var what = action switch { "sleep" => "go to sleep", "restart" => "restart", _ => "shut down" };
            throw new InvalidOperationException($"The PC did not {what}. It may not be allowed from this session ({e.Message}).", e);
        }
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
