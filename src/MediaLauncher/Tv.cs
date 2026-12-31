using TclDisplay;

namespace MediaLauncher;

/// <summary>Null means the TV did not say.</summary>
public sealed record TvState(bool Available, bool On, string? Input, int? Volume, bool? Muted)
{
    public static readonly TvState Unknown = new(false, false, null, null, null);
}

/// <summary>Keeps track of the TV and runs commands on it.</summary>
public sealed class Tv(TvConfig config, TclTv? tv) : IDisposable
{
    public static readonly string[] Inputs = ["HDMI1", "HDMI2", "Android"];

    private readonly SemaphoreSlim _polling = new(1, 1);
    private CancellationTokenSource _turningOn = new();
    private bool _hasAnswered;

    public bool Enabled => tv is not null;
    public TvState State { get; private set; } = TvState.Unknown;
    public event Action? Changed;

    public static Tv Create(TvConfig config) => new(config, config.Enabled ? new TclTv(config.Port) : null);

    /// <summary>Turns the TV on and picks this PC's input. A TV that is still booting gets time to answer.</summary>
    public async Task OnAsync(TimeSpan patience)
    {
        if (tv is null) return;
        var ct = RestartTurningOn();
        await RetryAsync(() => config.Mode == TvMode.Power ? tv.PowerOnAsync(ct) : tv.UnblankAndUnmuteAsync(ct), patience, ct).ConfigureAwait(false);
        await RetryAsync(() => tv.SelectInputAsync(ParseInput(config.Input), ct), patience, ct).ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }

    public async Task OffAsync()
    {
        if (tv is null) return;
        RestartTurningOn();
        await _polling.WaitAsync().ConfigureAwait(false); // a poll under way would report it as still on
        try
        {
            await RetryAsync(() => config.Mode == TvMode.Power ? tv.PowerOffAsync() : tv.BlankAndMuteAsync(),
                TimeSpan.FromSeconds(3), default).ConfigureAwait(false);
            _hasAnswered = true;
            Set(State with { Available = true, On = false });
        }
        finally { _polling.Release(); }
    }

    public Task SetInputAsync(string input) => DoAsync(t => t.SelectInputAsync(ParseInput(input)));
    public Task SetVolumeAsync(int volume) => DoAsync(t => t.SetVolumeAsync(volume));
    public Task SetMuteAsync(bool mute) => DoAsync(t => t.SetMuteAsync(mute));

    public async Task RefreshAsync()
    {
        if (tv is null) return;
        await _polling.WaitAsync().ConfigureAwait(false);
        try
        {
            var on = await tv.GetScreenOnAsync().ConfigureAwait(false);
            _hasAnswered = true;
            Set(new(true, on,
                await TryAsync(async () => Name(await tv.GetInputAsync().ConfigureAwait(false))).ConfigureAwait(false),
                await TryAsync<int?>(async () => await tv.GetVolumeAsync().ConfigureAwait(false)).ConfigureAwait(false),
                await TryAsync<bool?>(async () => await tv.GetMuteAsync().ConfigureAwait(false)).ConfigureAwait(false)));
        }
        catch (TvException e)
        {
            // A TV that answered before and is silent now is in standby. One that never answered may not
            // even be connected, and a port that can't be opened says nothing about the TV.
            var standby = _hasAnswered && e.InnerException is null;
            if (State.Available && !standby) Log.Write($"TV: {e.Message}");
            Set(standby ? new(true, false, null, null, null) : TvState.Unknown);
        }
        finally { _polling.Release(); }
    }

    public async Task PollAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do await RefreshAsync().ConfigureAwait(false);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
    }

    public void Dispose()
    {
        _turningOn.Cancel();
        tv?.Dispose();
    }

    private async Task DoAsync(Func<TclTv, Task> command)
    {
        if (tv is null) return;
        await RetryAsync(() => command(tv), TimeSpan.FromSeconds(2), default).ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }

    private CancellationToken RestartTurningOn()
    {
        var next = new CancellationTokenSource();
        Interlocked.Exchange(ref _turningOn, next).Cancel();
        return next.Token;
    }

    private static async Task RetryAsync(Func<Task> action, TimeSpan patience, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + patience;
        while (true)
        {
            try
            {
                await action().ConfigureAwait(false);
                return;
            }
            catch (TvException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<T?> TryAsync<T>(Func<Task<T>> query)
    {
        try { return await query().ConfigureAwait(false); }
        catch (TvException) { return default; }
    }

    private static TvInput ParseInput(string input) => input switch
    {
        "HDMI1" => TvInput.Hdmi1,
        "HDMI2" => TvInput.Hdmi2,
        "Android" => TvInput.Android,
        _ => throw new ArgumentException($"unknown TV input {input}"),
    };

    private static string? Name(TvInput input) => input switch
    {
        TvInput.Hdmi1 => "HDMI1",
        TvInput.Hdmi2 => "HDMI2",
        TvInput.Android => "Android",
        _ => null, // DisplayPort can be reported but not selected
    };

    private void Set(TvState state)
    {
        if (state == State) return;
        State = state;
        Changed?.Invoke();
    }
}
