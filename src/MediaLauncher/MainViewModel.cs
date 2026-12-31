using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MediaLauncher;

public sealed partial class TileViewModel(AppEntry app) : ObservableObject
{
    public AppEntry App => app;
    public string Name => app.Name;
    public string Subtitle => app.Subtitle;
    public IBrush Background { get; } = Color.TryParse(app.Color, out var color) ? new SolidColorBrush(color) : Brushes.SlateGray;
    public Geometry Icon { get; } = Geometry.Parse(app.Icon switch
    {
        "film" => "F0 M4,12 H92 V84 H4 Z M12,20 H22 V30 H12 Z M12,43 H22 V53 H12 Z M12,66 H22 V76 H12 Z M74,20 H84 V30 H74 Z M74,43 H84 V53 H74 Z M74,66 H84 V76 H74 Z M32,20 H64 V44 H32 Z M32,52 H64 V76 H32 Z",
        "play" => "F0 M16,14 H80 A14,14 0 0 1 94,28 V68 A14,14 0 0 1 80,82 H16 A14,14 0 0 1 2,68 V28 A14,14 0 0 1 16,14 Z M38,30 V66 L68,48 Z",
        "music" => "F1 M34,10 L88,2 V70 A15,12 0 1 1 78,59 V24 L44,29 V80 A15,12 0 1 1 34,69 Z",
        _ => "F1 M8,8 H42 V42 H8 Z M54,8 H88 V42 H54 Z M8,54 H42 V88 H8 Z M54,54 H88 V88 H54 Z",
    });

    [ObservableProperty] public partial string Status { get; set; } = "";
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly Hub _hub;
    private readonly MqttBridge? _mqtt;
    private readonly string? _configProblem;
    private string? _lastRunning;

    public TileViewModel[] Tiles { get; }
    public bool HasTv => _hub.Tv.Enabled;

    [ObservableProperty] public partial string Time { get; set; } = "";
    [ObservableProperty] public partial string Date { get; set; } = "";
    [ObservableProperty] public partial string HomeAssistant { get; set; } = "";
    [ObservableProperty] public partial string TvText { get; set; } = "";
    [ObservableProperty] public partial string NowPlaying { get; set; } = "";
    [ObservableProperty] public partial string Hint { get; set; } = "";
    [ObservableProperty] public partial string Notice { get; set; } = "";
    /// <summary>True while an app covers the home screen, so the window should be out of the way.</summary>
    [ObservableProperty] public partial bool AppInFront { get; set; }

    /// <summary>True when the app coming to the front was already running behind this screen.</summary>
    public bool Resuming { get; private set; }

    public MainViewModel(Hub hub, MqttBridge? mqtt, string? configProblem)
    {
        (_hub, _mqtt, _configProblem) = (hub, mqtt, configProblem);
        Tiles = [.. hub.Config.Apps.Select(a => new TileViewModel(a))];
        hub.Apps.Changed += RefreshSoon;
        hub.Media.Changed += RefreshSoon;
        hub.Tv.Changed += RefreshSoon;
        if (mqtt is not null) mqtt.Changed += RefreshSoon;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => UpdateClock();
        timer.Start();
        UpdateClock();
        Refresh();
    }

    public void Launch(TileViewModel tile)
    {
        Notice = "";
        if (_hub.Apps.Running?.Id != tile.App.Id) tile.Status = "Starting";
        Run("app", tile.App.Id);
    }

    public void StopApp() => Run("stop", "");
    public void Send(string mediaCommand) { if (_hub.Media.Available) Run("media", mediaCommand); }
    public void Power(string action) => Run("power", action);
    public void TvOff() => Run("tv_power", "OFF");

    /// <summary>Commands from this screen report their problems on it.</summary>
    private async void Run(string command, string value)
    {
        try { await Task.Run(() => _hub.ExecuteAsync(command, value)); }
        catch (Exception e)
        {
            Log.Write($"{command}: {e.Message}");
            Notice = e.Message;
        }
    }

    private void RefreshSoon() => Dispatcher.UIThread.Post(Refresh);

    private void Refresh()
    {
        var running = _hub.Apps.Running;
        var media = _hub.Media.State;
        foreach (var tile in Tiles)
            tile.Status = tile.App.Id != running?.Id ? tile.App.NeedsSetup ? "Needs its address" : ""
                : media.Status switch { "playing" => "Playing", "paused" => "Paused", _ => "Open" };

        Notice = _hub.Apps.Error ?? _configProblem ?? "";
        HomeAssistant = _mqtt switch { null => "", { Connected: true } => "Home Assistant connected", _ => "Home Assistant offline" };
        TvText = !HasTv ? "" : _hub.Tv.State switch
        {
            { Available: false } => "TV not answering",
            { On: true, Volume: { } volume } => $"TV on, volume {volume}",
            { On: true } => "TV on",
            _ => "TV off",
        };
        NowPlaying = running is null || media.Status == "idle" ? ""
            : string.Join(" by ", new[] { media.Title, media.Artist }.Where(s => s.Length > 0));
        Hint = running is null ? "" : media.Status switch
        {
            "playing" => "Space to pause, Delete to close",
            "paused" => "Space to play, Delete to close",
            _ => "Delete to close",
        };
        Resuming = running is not null && running.Id == _lastRunning;
        _lastRunning = running?.Id;
        AppInFront = _hub.Apps.InFront;
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        Time = now.ToShortTimeString();
        Date = now.ToString("dddd, MMMM d");
    }
}
