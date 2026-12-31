using System.IO.Pipes;

namespace Nocturne;

/// <summary>
/// Lets "nocturne home" and friends reach the running launcher, for keys and remote buttons
/// that have to work while an app is in front.
/// </summary>
public static class Ipc
{
    private static string PipeName => $"nocturne-{Environment.UserName}";

    /// <summary>Turns command line words into a hub command, or null if they are not one.</summary>
    public static (string Command, string Value)? Parse(string[] args) => args switch
    {
        ["home"] => ("app", Hub.Home),
        ["launch", var id] => ("app", id),
        ["stop"] => ("stop", ""),
        ["quit"] => ("quit", ""),
        ["play-pause" or "next" or "previous"] => ("media", args[0]),
        ["tv", "on" or "off"] => ("tv_power", args[1].ToUpperInvariant()),
        _ => null,
    };

    /// <summary>False when no launcher is running.</summary>
    public static bool TrySend(string command, string value)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(300);
            using var writer = new StreamWriter(pipe);
            writer.Write($"{command}\n{value}");
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException) { return false; }
    }

    public static async Task ListenAsync(Hub hub, CancellationToken ct)
    {
        while (true)
        {
            await using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
            using var reader = new StreamReader(pipe);
            var parts = (await reader.ReadToEndAsync(ct).ConfigureAwait(false)).Split('\n', 2);
            if (parts is [var command, var value]) hub.ExecuteAsync(command, value).Forget(command);
        }
    }
}
