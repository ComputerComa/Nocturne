using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MediaLauncher;

/// <summary>Runs one app at a time. The app is either in front or, for music, behind the home screen.</summary>
public sealed partial class AppRunner
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;

    public AppEntry? Running { get; private set; }
    public bool InFront { get; private set; }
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
                    Start(app);
                }
                InFront = Running is not null;
            }
        }
        finally { _gate.Release(); }
        Changed?.Invoke();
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

    private void Start(AppEntry app)
    {
        var args = app.Args.Select(Shell.ExpandHome);
        // setsid gives the app its own process group, so that its helpers can be closed with it.
        var info = OperatingSystem.IsLinux()
            ? new ProcessStartInfo("setsid", args.Prepend(app.Command))
            : new ProcessStartInfo(app.Command, args);
        info.UseShellExecute = false;
        try
        {
            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            var clock = Stopwatch.StartNew();
            process.Exited += (_, _) => OnExitedAsync(process, app, clock.Elapsed).Forget("app exit");
            _process = process;
            process.Start();
            Running = app;
            Log.Write($"started {app.Id}");
        }
        catch (Win32Exception e)
        {
            _process = null;
            Error = $"{app.Name} can't start: {e.Message}";
        }
    }

    private async Task OnExitedAsync(Process process, AppEntry app, TimeSpan ran)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_process != process) return; // we closed it ourselves
            if (process.ExitCode != 0 && ran < TimeSpan.FromSeconds(10))
                Error = $"{app.Name} closed right after starting (code {process.ExitCode}).";
            Log.Write($"{app.Id} exited with code {process.ExitCode}");
            Clear();
        }
        finally { _gate.Release(); }
        Changed?.Invoke();
    }

    private async Task StopCoreAsync()
    {
        if (_process is not { } process || Running is not { } app) return;
        Clear();
        if (process.HasExited) return;
        try
        {
            if (app.Stop.Length > 0) await Shell.RunAsync(app.Stop[0], app.Stop[1..]).ConfigureAwait(false);
            else if (OperatingSystem.IsLinux()) Kill(-process.Id, 15);
            else process.CloseMainWindow();
        }
        catch (Exception e) { Log.Write($"closing {app.Id}: {e.Message}"); }

        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try { await process.WaitForExitAsync(patience.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            Log.Write($"{app.Id} did not close, killing it");
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // it closed just now
        }
    }

    private void Clear()
    {
        _process = null;
        Running = null;
        InFront = false;
    }

    [LibraryImport("libc", EntryPoint = "kill")]
    private static partial int Kill(int pid, int signal);
}
