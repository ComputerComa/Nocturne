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
    [InlineData("""{"mqtt":{"hots":"x"}}""")]
    [InlineData("""{"mqtt":{"deviceId":"a/b"}}""")]
    [InlineData("""{"tv":{"input":"HDMI3"}}""")]
    [InlineData("""{"apps":[{"id":"a","name":"Home","command":"x"}]}""")]
    public void Mistakes_are_reported(string json) => Assert.Throws<JsonException>(() => Config.Parse(json));
}

public class DiscoveryTests
{
    [Fact]
    public void Every_enabled_entity_is_complete()
    {
        var entities = new Discovery(Config.Default, media: true, tv: true).Payload()["cmps"]!.AsObject();
        Assert.Equal(12, entities.Count);
        Assert.All(entities, e =>
        {
            Assert.NotNull(e.Value!["p"]);
            Assert.NotNull(e.Value!["unique_id"]);
            Assert.NotNull(e.Value!["availability"]);
        });
    }

    [Fact]
    public void Disabled_features_are_removed_from_Home_Assistant()
    {
        var config = Config.Default with { RemotePower = false };
        var entities = new Discovery(config, media: false, tv: false).Payload()["cmps"]!.AsObject();
        Assert.Equal("app", Assert.Single(entities, e => e.Value!.AsObject().Count > 1).Key);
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
