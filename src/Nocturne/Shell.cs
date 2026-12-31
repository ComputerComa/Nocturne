using System.Diagnostics;

namespace Nocturne;

public static class Shell
{
    public static bool Exists(string command)
    {
        if (command.Contains('/') || command.Contains('\\')) return File.Exists(command);
        string[] suffixes = OperatingSystem.IsWindows() ? [".exe", ".cmd", ".bat", ""] : [""];
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Any(dir => suffixes.Any(s => File.Exists(Path.Combine(dir, command + s))));
    }

    public static Task RunAsync(string command, params string[] args) => RunAsync(command, args, quiet: false);

    /// <summary>For a command whose complaints are expected and would only fill the log.</summary>
    public static Task RunQuietlyAsync(string command, params string[] args) => RunAsync(command, args, quiet: true);

    private static async Task RunAsync(string command, string[] args, bool quiet)
    {
        // What a quiet command prints goes into a pipe that nobody reads, which is fine for a line or two.
        using var process = Process.Start(new ProcessStartInfo(command, args) { UseShellExecute = false, RedirectStandardError = quiet })
            ?? throw new InvalidOperationException($"{command} did not start");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        if (process.ExitCode != 0) throw new InvalidOperationException($"{command} failed with code {process.ExitCode}");
    }

    /// <summary>Runs a command and returns what it printed.</summary>
    public static async Task<string> ReadAsync(string command, params string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo(command, args)
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })
            ?? throw new InvalidOperationException($"{command} did not start");
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var text = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        return process.ExitCode == 0 ? text : throw new InvalidOperationException($"{command} failed with code {process.ExitCode}");
    }

    /// <summary>Expands ~/ at the start of a value, also after an = as in --user-data-dir=~/x.</summary>
    public static string ExpandHome(string arg)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (arg.StartsWith("~/")) return home + arg[1..];
        var at = arg.StartsWith("--") ? arg.IndexOf("=~/", StringComparison.Ordinal) : -1;
        return at < 0 ? arg : arg[..(at + 1)] + home + arg[(at + 2)..];
    }
}
