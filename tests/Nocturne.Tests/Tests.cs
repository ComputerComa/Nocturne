using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Nocturne;
using Xunit;

public class ConfigTests
{
    [Fact]
    public void First_start_writes_a_private_file_that_loads_again()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "sub", "config.json");
        var first = Config.Load(path);
        Assert.Equal(["Jellyfin", "YouTube", "Music"], first.Apps.Select(a => a.Name));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        Assert.Equal(first.Apps[0].Args, Config.Load(path).Apps[0].Args);
    }

    [Theory]
    [InlineData("""{"homeAssistant":{"prot":8765}}""")]
    [InlineData("""{"homeAssistant":{"port":80}}""")]
    [InlineData("""{"tv":{"input":"HDMI3"}}""")]
    [InlineData("""{"apps":[{"id":"a","name":"Home","command":"x"}]}""")]
    public void Mistakes_are_reported(string json) => Assert.Throws<JsonException>(() => Config.Parse(json));
}

public class OldConfigTests
{
    [Fact]
    public void Settings_with_mqtt_still_load() =>
        Assert.True(Config.Parse("""{"mqtt":{"host":"","deviceId":"x"}}""").HomeAssistant.Enabled);
}

public class LinkTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static string Wrong(string code) => code == "000000" ? "000001" : "000000";

    [Fact]
    public void A_code_works_once()
    {
        var pairing = new Pairing(new Clock());
        Assert.Equal("pairing_closed", pairing.Try("123456"));
        pairing.Start();
        var code = pairing.Code!;
        Assert.Equal("wrong_code", pairing.Try(Wrong(code)));
        Assert.Null(pairing.Try(code));
        Assert.Equal("pairing_closed", pairing.Try(code));
    }

    [Fact]
    public void A_code_ends_after_five_tries_or_its_time()
    {
        var clock = new Clock();
        var pairing = new Pairing(clock);
        pairing.Start();
        var code = pairing.Code!;
        for (var i = 0; i < 5; i++) Assert.Equal("wrong_code", pairing.Try(Wrong(code)));
        Assert.Equal("pairing_closed", pairing.Try(code));
        pairing.Start();
        code = pairing.Code!;
        clock.Now += Pairing.Lifetime;
        Assert.Equal("pairing_closed", pairing.Try(code));
        Assert.Null(pairing.Code);
    }

    [Fact]
    public void Tokens_survive_a_restart_until_forgotten_and_are_not_readable()
    {
        var folder = Path.Combine(Directory.CreateTempSubdirectory().FullName, "x");
        var store = new LinkStore(folder);
        Assert.False(store.Paired);
        var token = store.NewToken();
        var again = new LinkStore(folder);
        Assert.True(again.Knows(token));
        Assert.Equal((store.Id, store.Certificate.Thumbprint), (again.Id, again.Certificate.Thumbprint));
        Assert.All(Directory.GetFiles(folder), f => Assert.DoesNotContain(token, File.ReadAllText(f)));
        if (!OperatingSystem.IsWindows())
            Assert.All(Directory.GetFiles(folder), f => Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(f)));
        again.Forget(token);
        Assert.False(new LinkStore(folder).Paired);
    }

    [Fact]
    public async Task Over_the_network_a_code_gives_a_token_and_a_token_obeys_remotePower()
    {
        var ct = TestContext.Current.CancellationToken;
        using var hub = new Hub(Config.Default with { RemotePower = false, HomeAssistant = new() { Port = 0 } }, Tv.Create(new()), new Media());
        var server = new LinkServer(hub, new LinkStore(Path.Combine(Directory.CreateTempSubdirectory().FullName, "x")));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        server.RunAsync(stop.Token).Forget("test");
        while (server.Port == 0) await Task.Delay(10, ct);

        async Task<JsonElement[]> Talk(int answers, params string[] messages)
        {
            using var socket = new ClientWebSocket();
            socket.Options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            await socket.ConnectAsync(new($"wss://127.0.0.1:{server.Port}/nocturne"), ct);
            foreach (var m in messages) await socket.SendAsync(Encoding.UTF8.GetBytes(m), WebSocketMessageType.Text, true, ct);
            var got = new List<JsonElement>();
            var buffer = new byte[20000];
            while (got.Count < answers)
            {
                var part = await socket.ReceiveAsync(buffer, ct);
                got.Add(JsonDocument.Parse(buffer.AsMemory(0, part.Count)).RootElement.Clone());
            }
            return [.. got];
        }

        Assert.Equal("not_paired", (await Talk(1, """{"type":"auth","token":""}"""))[0].GetProperty("error").GetString());
        Assert.Equal("pairing_closed", (await Talk(1, """{"type":"pair","code":""}"""))[0].GetProperty("error").GetString());
        server.StartPairing();
        var token = (await Talk(1, $$"""{"type":"pair","code":"{{server.Pairing.Code}}"}"""))[0].GetProperty("token").GetString();
        foreach (var (command, value) in new[] { ("power", "restart"), ("quit", "") })
        {
            var answers = await Talk(3, $$"""{"type":"auth","token":"{{token}}"}""", $$"""{"type":"command","id":7,"command":"{{command}}","value":"{{value}}"}""");
            var result = answers.Single(a => a.GetProperty("type").GetString() == "result");
            Assert.Contains("not allowed", result.GetProperty("error").GetString());
        }
        await stop.CancelAsync();
    }

    [Fact]
    public void Remote_power_follows_the_settings()
    {
        string[] Actions(Config config) { using var hub = new Hub(config, Tv.Create(new()), new Media()); return hub.PowerActions; }
        Assert.Equal(["sleep", "restart", "shutdown"], Actions(Config.Default));
        Assert.Equal(["restart", "shutdown"], Actions(Config.Default with { Sleep = false }));
        Assert.Empty(Actions(Config.Default with { RemotePower = false }));
    }
}

public class SmallTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [Fact]
    public void Media_line_is_read()
    {
        Assert.Equal(new MediaState("playing", "Miles Davis", "So\tWhat", "Kind of Blue", 562, 1.5, Now, "file:///a.png", "feishin"),
            MediaState.Parse("Playing\tfeishin\t562000000\t1500000\tfile:///a.png\tMiles Davis\tKind of Blue\tSo\tWhat", Now));
        Assert.Equal(new MediaState("paused", "", "Live", At: Now, Player: "x"), MediaState.Parse("Paused\tx\t\t\t\t\t\tLive", Now));
        Assert.Equal(MediaState.Idle, MediaState.Parse("", Now));
        Assert.Equal(MediaState.Idle, MediaState.Parse("Stopped\t\t\t\t\t\t\t", Now));
    }

    [Theory]
    [InlineData("playing", 11, 10, false)] // time passed
    [InlineData("playing", 60, 10, true)]  // someone skipped ahead
    [InlineData("paused", 1, 10, false)]
    [InlineData("paused", 11, 10, true)]
    public void Only_jumps_in_the_position_count_as_changes(string status, double position, double later, bool differs)
    {
        var old = new MediaState(status, "", "x", Position: 1, At: Now);
        Assert.Equal(differs, (old with { Position = position, At = Now.AddSeconds(later) }).DiffersFrom(old));
    }

    [Fact]
    public void Volume_is_read()
    {
        Assert.Equal(new VolumeState(40, false), VolumeState.Parse("Volume: 0.40\n"));
        Assert.Equal(new VolumeState(100, true), VolumeState.Parse("Volume: 1.20 [MUTED]\n"));
        Assert.Null(VolumeState.Parse("Node not found"));
    }

    [Fact]
    public void Only_pictures_are_passed_on()
    {
        Assert.Equal("image/png", Artwork.Read([0x89, (byte)'P', (byte)'N', (byte)'G', 1])?.Type);
        Assert.Null(Artwork.Read("<html>"u8.ToArray()));
        Assert.Null(Artwork.Read([]));
    }

    [Fact]
    public void Home_folder_is_expanded()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(home + "/x", Shell.ExpandHome("~/x"));
        Assert.Equal($"--dir={home}/x", Shell.ExpandHome("--dir=~/x"));
        Assert.Equal("http://host/?a=~/x", Shell.ExpandHome("http://host/?a=~/x"));
    }

    [Theory]
    [InlineData("power", "explode")]
    [InlineData("tv_volume", "101")]
    [InlineData("volume", "101")]
    [InlineData("seek", "-5")]
    [InlineData("app", "nope")]
    [InlineData("other", "")]
    public async Task Nonsense_commands_are_refused(string command, string value)
    {
        using var hub = new Hub(Config.Default, Tv.Create(new()), new Media());
        await Assert.ThrowsAsync<ArgumentException>(() => hub.ExecuteAsync(command, value));
    }
}

public class AppRunnerTests
{
    private static AppEntry App(string id, string script, bool keep = false) =>
        new() { Id = id, Name = id, Command = "sh", Args = ["-c", script], KeepRunning = keep };

    [Fact]
    public async Task Music_survives_going_home_and_a_broken_tile_but_not_another_app()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "uses sh");
        var runner = new AppRunner();
        await runner.LaunchAsync(App("music", "sleep 60", keep: true));
        await runner.HomeAsync();
        Assert.Equal(("music", false), (runner.Running!.Id, runner.InFront));

        await runner.LaunchAsync(App("x", "") with { Command = "not-installed" });
        Assert.Equal(("music", false), (runner.Running!.Id, runner.InFront));
        Assert.Contains("not installed", runner.Error);

        await runner.LaunchAsync(App("film", "sleep 60"));
        Assert.Equal(("film", true), (runner.Running!.Id, runner.InFront));
        await runner.HomeAsync();
        Assert.Null(runner.Running);
    }

    [Fact]
    public async Task An_app_that_fails_right_away_brings_the_home_screen_back()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "uses sh");
        var runner = new AppRunner();
        await runner.LaunchAsync(App("bad", "sleep 0.2; exit 3"));
        for (var i = 0; runner.Running is not null && i < 50; i++) await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(runner.InFront);
        Assert.Contains("code 3", runner.Error);
    }
}
