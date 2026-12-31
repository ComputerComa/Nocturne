using System.Text.Json;
using MediaLauncher;
using Xunit;

public class ConfigTests
{
    [Fact]
    public void First_start_writes_a_private_file_that_loads_again()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "sub", "config.json");
        var first = Config.Load(path);
        Assert.Equal(["Jellyfin", "YouTube", "Navidrome"], first.Apps.Select(a => a.Name));
        Assert.True(first.Apps[2].NeedsSetup);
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
    [Fact]
    public void Media_line_is_read()
    {
        Assert.Equal(new MediaState("playing", "Miles Davis", "So What"), MediaState.Parse("Playing\tMiles Davis\tSo What"));
        Assert.Equal(MediaState.Idle, MediaState.Parse(""));
        Assert.Equal(MediaState.Idle, MediaState.Parse("Stopped\t\t"));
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
