using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaLauncher;

public sealed record AppEntry
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Subtitle { get; init; } = "";
    /// <summary>film, play, music or app.</summary>
    public string Icon { get; init; } = "app";
    public string Color { get; init; } = "#4A5A6A";
    public required string Command { get; init; }
    public string[] Args { get; init; } = [];
    /// <summary>Optional command that closes the app cleanly, needed for Flatpak apps.</summary>
    public string[] Stop { get; init; } = [];
    /// <summary>Keep the app running, for music, when returning to the home screen.</summary>
    public bool KeepRunning { get; init; }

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
    public string DeviceName { get; init; } = "Media PC";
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
        "medialauncher", "config.json");

    public static Config Default { get; } = new()
    {
        Apps =
        [
            new()
            {
                Id = "jellyfin", Name = "Jellyfin", Subtitle = "Movies and shows", Icon = "film", Color = "#6B4FA0",
                Command = "flatpak", Args = ["run", "org.jellyfin.JellyfinDesktop"],
                Stop = ["flatpak", "kill", "org.jellyfin.JellyfinDesktop"],
            },
            new()
            {
                Id = "youtube", Name = "YouTube", Subtitle = "Videos", Icon = "play", Color = "#B3362B",
                Command = "flatpak", Args = ["run", "rocks.shy.VacuumTube"],
                Stop = ["flatpak", "kill", "rocks.shy.VacuumTube"],
            },
            new()
            {
                Id = "navidrome", Name = "Navidrome", Subtitle = "Music", Icon = "music", Color = "#1F6F8B",
                Command = "chromium",
                Args =
                [
                    "--kiosk", "http://CHANGE-ME:4533", "--user-data-dir=~/.local/share/medialauncher/navidrome",
                    "--no-first-run", "--password-store=basic", "--autoplay-policy=no-user-gesture-required",
                ],
                KeepRunning = true,
            },
        ],
    };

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
