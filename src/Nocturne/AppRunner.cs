using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Nocturne;

/// <summary>
/// Runs one app at a time. The app is either in front or, for music, behind the home screen. With a
/// <see cref="Desktop"/> it also makes the app's windows fullscreen and notices when they are closed, which
/// matters for apps that keep running without a window.
/// </summary>
public sealed partial class AppRunner(Desktop? desktop = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;
    private CancellationTokenSource _watching = new();
    private HashSet<nint> _windows = [];

    public AppEntry? Running { get; private set; }
    /// <summary>The app was asked to be in front. It may still be starting.</summary>
    public bool InFront { get; private set; }
    /// <summary>The app has a window to show.</summary>
    public bool Ready { get; private set; }
    /// <summary>Why the last app did not start or closed, if it went wrong.</summary>
    public string? Error { get; private set; }

    public event Action? Changed;

    public async Task LaunchAsync(AppEntry app)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Error = null;
            // Checked before anything is closed, so that a tile that can't work does not stop the music.
            if (app.NeedsSetup) Error = $"Set the {app.Name} address in config.json first.";
            else if (!Shell.Exists(app.Command)) Error = $"{app.Name} can't start: {app.Command} is not installed.";
            else
            {
                if (Running?.Id != app.Id)
                {
                    await StopCoreAsync().ConfigureAwait(false);
                    await StartAsync(app).ConfigureAwait(false);
                }
                InFront = Running is not null;
            }
            if (Error is not null) Log.Write(Error);
        }
        finally { _gate.Release(); }
        Changed?.Invoke();
        if (Ready) ShowApp();
    }

    /// <summary>Back to the home screen. Music keeps playing, anything else is closed.</summary>
    public async Task HomeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            InFront = false;
            Changed?.Invoke(); // show the home screen now, closing the app can take a moment
            if (Running is { KeepRunning: false }) await StopCoreAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
        Changed?.Invoke();
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await StopCoreAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
        Changed?.Invoke();
    }

    public void DismissError()
    {
        if (Error is null) return;
        Error = null;
        Changed?.Invoke();
    }

    private async Task StartAsync(AppEntry app)
    {
        // A copy left over from before a crash or an update would swallow the new start.
        if (app.Stop.Length > 0)
        {
            try { await Shell.RunQuietlyAsync(app.Stop[0], app.Stop[1..]).ConfigureAwait(false); }
            catch (Exception) { } // normal: there was none
        }

        var args = app.Args.Select(Shell.ExpandHome);
        // setsid gives the app its own process group, so that its helpers can be closed with it.
        var info = OperatingSystem.IsLinux()
            ? new ProcessStartInfo("setsid", args.Prepend(app.Command))
            : new ProcessStartInfo(app.Command, args);
        info.UseShellExecute = false;
        var before = desktop?.AppWindows() ?? [];
        try
        {
            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            var clock = Stopwatch.StartNew();
            process.Exited += (_, _) => OnExitedAsync(process, app, clock.Elapsed).Forget("app exit");
            _process = process;
            process.Start();
            Running = app;
            Log.Write($"started {app.Id}");
            _watching = new CancellationTokenSource();
            WatchAsync(app, before, _watching.Token).Forget($"watching {app.Id}");
        }
        catch (Win32Exception e)
        {
            _process = null;
            Error = $"{app.Name} can't start: {e.Message}";
        }
    }

    private async Task WatchAsync(AppEntry app, HashSet<nint> before, CancellationToken ct)
    {
        if (desktop is null)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            SetReady();
            return;
        }

        var clock = Stopwatch.StartNew();
        var settled = new HashSet<nint>();
        var goneSince = TimeSpan.Zero;
        while (true)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), ct).ConfigureAwait(false);
            var windows = desktop.AppWindows();
            windows.ExceptWith(before);
            _windows = windows;

            foreach (var window in windows.Where(w => !settled.Contains(w)))
            {
                // Only until it worked once, so that leaving fullscreen by hand stays possible.
                if (!app.Fullscreen || desktop.IsDialog(window) || desktop.IsFullscreen(window))
                {
                    settled.Add(window);
                    Log.Write($"{app.Id} window {desktop.Describe(window)} ready after {clock.Elapsed.TotalSeconds:0.0} s");
                    SetReady();
                    if (InFront) desktop.Activate(window);
                }
                else desktop.MakeFullscreen(window);
            }

            if (windows.Count > 0) goneSince = TimeSpan.Zero;
            else if (!Ready)
            {
                if (clock.Elapsed < TimeSpan.FromSeconds(app.StartTimeout)) continue;
                await EndAsync(app, $"{app.Name} did not open a window within {app.StartTimeout} seconds.").ConfigureAwait(false);
                return;
            }
            else if (goneSince == TimeSpan.Zero) goneSince = clock.Elapsed;
            else if (clock.Elapsed - goneSince > TimeSpan.FromSeconds(1.5)) // splash screens leave a short gap
            {
                Log.Write($"{app.Id} closed its window");
                await EndAsync(app, null).ConfigureAwait(false);
                return;
            }
        }

        void SetReady()
        {
            if (Ready || ct.IsCancellationRequested) return;
            Ready = true;
            Changed?.Invoke();
        }
    }

    private async Task EndAsync(AppEntry app, string? error)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Running != app) return;
            await StopCoreAsync().ConfigureAwait(false);
            Error = error;
            if (error is not null) Log.Write(error);
        }
        finally { _gate.Release(); }
        Changed?.Invoke();
    }

    private void ShowApp()
    {
        foreach (var window in _windows) desktop?.Activate(window);
    }

    private async Task OnExitedAsync(Process process, AppEntry app, TimeSpan ran)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_process != process) return; // we closed it ourselves
            Log.Write($"{app.Id} exited with code {process.ExitCode}");
            if (process.ExitCode != 0)
                Error = ran < TimeSpan.FromSeconds(10)
                    ? $"{app.Name} closed right after starting (code {process.ExitCode})."
                    : $"{app.Name} stopped unexpectedly (code {process.ExitCode}).";
            Clear();
        }
        finally { _gate.Release(); }
        Changed?.Invoke();
    }

    private async Task StopCoreAsync()
    {
        if (_process is not { } process || Running is not { } app) return;
        var windows = _windows;
        Clear();
        if (process.HasExited) return;

        // Politely first: as if its close button was pressed, so that the app can save what it needs to.
        if (desktop is not null && windows.Count > 0)
        {
            foreach (var window in windows) desktop.Close(window);
            if (await EndsWithinAsync(process, 3).ConfigureAwait(false)) return;
        }
        try
        {
            if (app.Stop.Length > 0) await Shell.RunAsync(app.Stop[0], app.Stop[1..]).ConfigureAwait(false);
            else if (OperatingSystem.IsLinux()) Kill(-process.Id, 15);
            else process.CloseMainWindow();
        }
        catch (Exception e) { Log.Write($"closing {app.Id}: {e.Message}"); }
        if (await EndsWithinAsync(process, 4).ConfigureAwait(false)) return;

        Log.Write($"{app.Id} did not close, killing it");
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { } // it closed just now
    }

    private static async Task<bool> EndsWithinAsync(Process process, int seconds)
    {
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try { await process.WaitForExitAsync(patience.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return false; }
        return true;
    }

    private void Clear()
    {
        _watching.Cancel();
        _process = null;
        _windows = [];
        Running = null;
        InFront = false;
        Ready = false;
    }

    [LibraryImport("libc", EntryPoint = "kill")]
    private static partial int Kill(int pid, int signal);
}
