using System.Diagnostics;

namespace MediaLauncher;

public static class Shell
{
    public static bool Exists(string command)
    {
        if (command.Contains('/') || command.Contains('\\')) return File.Exists(command);
        string[] suffixes = OperatingSystem.IsWindows() ? [".exe", ".cmd", ".bat", ""] : [""];
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Any(dir => suffixes.Any(s => File.Exists(Path.Combine(dir, command + s))));
    }

    public static async Task RunAsync(string command, params string[] args)
    {
        using var process = Process.Start(new ProcessStartInfo(command, args) { UseShellExecute = false })
            ?? throw new InvalidOperationException($"{command} did not start");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        if (process.ExitCode != 0) throw new InvalidOperationException($"{command} failed with code {process.ExitCode}");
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
