using System.Text.Json.Nodes;

namespace Nocturne;

/// <summary>Topics, and the message that makes Home Assistant create one device with all its entities.</summary>
public sealed class Discovery(Config config, bool media, bool tv)
{
    private readonly string _id = config.Mqtt.DeviceId;

    public string Topic => $"{config.Mqtt.DiscoveryPrefix}/device/{_id}/config";
    public string BirthTopic => $"{config.Mqtt.DiscoveryPrefix}/status";
    public string Availability => $"nocturne/{_id}/availability";
    public string AppState => $"nocturne/{_id}/app";
    public string MediaState => $"nocturne/{_id}/media";
    public string TvState => $"nocturne/{_id}/tv";
    public string TvAvailability => $"nocturne/{_id}/tv/availability";
    /// <summary>These three are for the Home Assistant plugin, which adds a media player.</summary>
    public string PlayerInfo => $"nocturne/{_id}/info";
    public string PlayerState => $"nocturne/{_id}/player";
    public string PlayerArt => $"nocturne/{_id}/art";
    public string CommandPrefix => $"nocturne/{_id}/command/";

    private static string Version => typeof(Discovery).Assembly.GetName().Version!.ToString(3);

    public string InfoJson() => new JsonObject { ["id"] = _id, ["name"] = config.Mqtt.DeviceName, ["version"] = Version }.ToJsonString();

    public JsonObject Payload()
    {
        var entities = new JsonObject();

        void Add(string key, string platform, bool enabled, JsonObject options)
        {
            // An entity with nothing but a platform is one that Home Assistant removes, so
            // turning a feature off in the config also cleans up there.
            if (!enabled)
            {
                entities[key] = new JsonObject { ["p"] = platform };
                return;
            }
            options["p"] = platform;
            options["unique_id"] = $"{_id}_{key}";
            // Home Assistant rejects an entity's own list next to one shared by the whole device.
            options["availability"] ??= new JsonArray(new JsonObject { ["topic"] = Availability });
            entities[key] = options;
        }

        JsonObject Button(string name, string icon, string command, string press) => new()
        {
            ["name"] = name, ["icon"] = icon, ["command_topic"] = CommandPrefix + command, ["payload_press"] = press,
        };

        JsonObject TvEntity(string name, string icon, string command, string field) => new()
        {
            ["name"] = name, ["icon"] = icon, ["command_topic"] = CommandPrefix + command, ["state_topic"] = TvState,
            ["value_template"] = $"{{{{ value_json.{field} }}}}",
            ["availability"] = new JsonArray(
                new JsonObject { ["topic"] = Availability }, new JsonObject { ["topic"] = TvAvailability }),
            ["availability_mode"] = "all",
        };

        Add("app", "select", true, new()
        {
            ["name"] = "App", ["icon"] = "mdi:television-play", ["state_topic"] = AppState,
            ["command_topic"] = CommandPrefix + "app",
            ["options"] = new JsonArray([Hub.Home, .. config.Apps.Select(a => (JsonNode)a.Name)]),
        });

        Add("playback", "sensor", media, new()
        {
            ["name"] = "Playback", ["icon"] = "mdi:play-pause", ["device_class"] = "enum",
            ["options"] = new JsonArray("playing", "paused", "idle"), ["state_topic"] = MediaState,
            ["value_template"] = "{{ value_json.status }}", ["json_attributes_topic"] = MediaState,
            ["json_attributes_template"] = "{{ {'artist': value_json.artist, 'title': value_json.title} | tojson }}",
        });
        Add("play_pause", "button", media, Button("Play or pause", "mdi:play-pause", "media", "play-pause"));
        Add("next", "button", media, Button("Next", "mdi:skip-next", "media", "next"));
        Add("previous", "button", media, Button("Previous", "mdi:skip-previous", "media", "previous"));

        Add("sleep", "button", config is { RemotePower: true, Sleep: true }, Button("Sleep", "mdi:power-sleep", "power", "sleep"));
        Add("restart", "button", config.RemotePower, Button("Restart", "mdi:restart", "power", "restart"));
        Add("shutdown", "button", config.RemotePower, Button("Shut down", "mdi:power", "power", "shutdown"));

        Add("tv_power", "switch", tv, TvEntity("TV", "mdi:television", "tv_power", "power"));
        Add("tv_mute", "switch", tv, TvEntity("TV mute", "mdi:volume-off", "tv_mute", "mute"));
        var input = TvEntity("TV input", "mdi:video-input-hdmi", "tv_input", "input");
        input["options"] = new JsonArray([.. Tv.Inputs.Select(i => (JsonNode)i)]);
        Add("tv_input", "select", tv, input);
        var volume = TvEntity("TV volume", "mdi:volume-high", "tv_volume", "volume");
        (volume["min"], volume["max"], volume["mode"]) = (0, 100, "slider");
        Add("tv_volume", "number", tv, volume);

        return new()
        {
            ["dev"] = new JsonObject
            {
                ["ids"] = new JsonArray(_id), ["name"] = config.Mqtt.DeviceName, ["mdl"] = "Nocturne",
            },
            ["o"] = new JsonObject { ["name"] = "nocturne", ["sw"] = Version },
            ["cmps"] = entities,
        };
    }

    public static string TvJson(TvState s) => new JsonObject
    {
        ["power"] = s.On ? "ON" : "OFF",
        ["mute"] = s.Muted switch { true => "ON", false => "OFF", null => null },
        ["input"] = s.Input,
        ["volume"] = s.Volume,
    }.ToJsonString();

    public static string MediaJson(MediaState s) => new JsonObject
    {
        ["status"] = s.Status, ["artist"] = s.Artist, ["title"] = s.Title,
    }.ToJsonString();
}
