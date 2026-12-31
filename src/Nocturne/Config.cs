using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nocturne;

public sealed record AppEntry
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Subtitle { get; init; } = "";
    /// <summary>film, play, music or app, or the path of a PNG, JPG or WebP picture.</summary>
    public string Icon { get; init; } = "app";
    public string Color { get; init; } = "#3B2F52";
    public required string Command { get; init; }
    public string[] Args { get; init; } = [];
    /// <summary>Optional command that closes the app cleanly, needed for Flatpak apps.</summary>
    public string[] Stop { get; init; } = [];
    /// <summary>Keep the app running, for music, when returning to the home screen.</summary>
    public bool KeepRunning { get; init; }
    /// <summary>Make the app's windows fullscreen when they open.</summary>
    public bool Fullscreen { get; init; } = true;
    /// <summary>Seconds the app gets to open a window before it counts as failed.</summary>
    public int StartTimeout { get; init; } = 60;

    [JsonIgnore]
    public bool NeedsSetup => Args.Append(Command).Any(a => a.Contains("CHANGE-ME"));
}

public sealed record MqttConfig
{
    /// <summary>Empty turns MQTT off.</summary>
    public string Host { get; init; } = "";
    public int Port { get; init; } = 1883;
    public bool Tls { get; init; }
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    public string DiscoveryPrefix { get; init; } = "homeassistant";
    /// <summary>Used in topics and entity ids. Changing it creates a new device in Home Assistant.</summary>
    public string DeviceId { get; init; } = "media-pc";
    public string DeviceName { get; init; } = "Nocturne";
}

public enum TvMode { Power, Screen }

public sealed record TvConfig
{
    public bool Enabled { get; init; }
    public string Port { get; init; } = OperatingSystem.IsWindows() ? "COM1" : "/dev/ttyS0";
    /// <summary>Power uses standby. Screen only blanks and mutes, for TVs that ignore power on over RS232.</summary>
    public TvMode Mode { get; init; } = TvMode.Power;
    /// <summary>The input this PC is plugged into: HDMI1 or HDMI2.</summary>
    public string Input { get; init; } = "HDMI1";
    /// <summary>Turn the TV on when the launcher starts or the PC wakes, and off when it sleeps or shuts down.</summary>
    public bool FollowPc { get; init; } = true;
}

public sealed record Config
{
    public AppEntry[] Apps { get; init; } = [];
    public MqttConfig Mqtt { get; init; } = new();
    public TvConfig Tv { get; init; } = new();
    /// <summary>Let Home Assistant put the PC to sleep, restart it and shut it down.</summary>
    public bool RemotePower { get; init; } = true;

    /// <summary>Offer Sleep. Turn off on a PC that can't sleep or should not.</summary>
    public bool Sleep { get; init; } = true;

    /// <summary>A program for the System menu that changes the PC's settings, such as xfce4-settings-manager.</summary>
    public string SettingsCommand { get; init; } = "";
    /// <summary>Returns to the home screen from any app, for example Super+H. Empty turns it off.</summary>
    public string HomeKey { get; init; } = "Super+H";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "nocturne", "config.json");

    public static Config Default { get; } = new()
    {
        Apps =
        [
            new()
            {
                Id = "jellyfin", Name = "Jellyfin", Subtitle = "Movies and shows", Icon = "film", Color = "#5B3A9E",
                Command = "flatpak", Args = ["run", "org.jellyfin.JellyfinDesktop"],
                Stop = ["flatpak", "kill", "org.jellyfin.JellyfinDesktop"],
            },
            new()
            {
                Id = "youtube", Name = "YouTube", Subtitle = "Videos", Icon = "play", Color = "#8F2B47",
                Command = "flatpak", Args = ["run", "rocks.shy.VacuumTube"],
                Stop = ["flatpak", "kill", "rocks.shy.VacuumTube"],
            },
            new()
            {
                Id = "music", Name = "Music", Subtitle = "Navidrome", Icon = "music", Color = "#2B4F8C",
                Command = "flatpak", Args = ["run", "org.jeffvli.feishin"],
                Stop = ["flatpak", "kill", "org.jeffvli.feishin"],
                KeepRunning = true,
            },
        ],
    };

    [JsonIgnore]
    public AppEntry? Settings => SettingsCommand.Length == 0 ? null
        : new() { Id = "settings", Name = "Settings", Command = SettingsCommand, Fullscreen = false };

    public static Config Parse(string text)
    {
        var config = JsonSerializer.Deserialize<Config>(text, Json) ?? throw new JsonException("The file is empty.");
        if (config.Apps.Select(a => a.Id).Distinct().Count() != config.Apps.Length
            || config.Apps.Select(a => a.Name).Append(Hub.Home).Distinct().Count() != config.Apps.Length + 1)
            throw new JsonException($"Every app needs its own id and name, and \"{Hub.Home}\" is reserved.");
        if (config.Mqtt.DeviceId.Length == 0 || !config.Mqtt.DeviceId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new JsonException("mqtt.deviceId may only use letters, digits, - and _.");
        if (config.Tv.Input is not ("HDMI1" or "HDMI2"))
            throw new JsonException("tv.input must be HDMI1 or HDMI2.");
        return config;
    }

    /// <summary>Reads the file, writing the default one first if there is none.</summary>
    public static Config Load(string path)
    {
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            // The file will hold the MQTT password.
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var writer = new StreamWriter(path, options);
            writer.WriteLine(JsonSerializer.Serialize(Default, Json));
        }
        return Parse(File.ReadAllText(path));
    }
}
