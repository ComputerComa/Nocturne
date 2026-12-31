namespace MediaLauncher;

public static class Log
{
    public static void Write(string message) => Console.Error.WriteLine($"{DateTime.Now:HH:mm:ss} {message}");

    /// <summary>For work nobody awaits: a failure is logged instead of lost.</summary>
    public static async void Forget(this Task task, string what)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Write($"{what}: {e.Message}"); }
    }
}
