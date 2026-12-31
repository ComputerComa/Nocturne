namespace Nocturne;

/// <summary>Writes to a file and to stderr. The previous file is kept once, so logs can't fill the disk.</summary>
public static class Log
{
    private const long MaxBytes = 1_000_000;
    private static readonly Lock Gate = new();
    private static string? _path;

    /// <summary>XDG state folder on Linux, for example ~/.local/state/nocturne.</summary>
    public static string Folder => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_STATE_HOME") is { Length: > 0 } state ? state
            : OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state"),
        "nocturne");

    public static void ToFile()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            _path = Path.Combine(Folder, "launcher.log");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Write($"no log file: {e.Message}"); }
    }

    public static void Write(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}";
        lock (Gate)
        {
            Console.Error.WriteLine(line);
            if (_path is null) return;
            try
            {
                if (new FileInfo(_path) is { Exists: true, Length: > MaxBytes }) File.Move(_path, _path + ".1", overwrite: true);
                File.AppendAllText(_path, line + "\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>For work nobody awaits: a failure is logged instead of lost.</summary>
    public static async void Forget(this Task task, string what)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Write($"{what}: {e}"); }
    }
}
