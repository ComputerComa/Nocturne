using Avalonia;
using Avalonia.Controls;

namespace MediaLauncher;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            if (Ipc.Parse(args) is not { } command)
            {
                Console.Error.WriteLine("usage: medialauncher [home | launch <app id> | stop | play-pause | next | previous | tv on | tv off]");
                return 2;
            }
            if (Ipc.TrySend(command.Command, command.Value)) return 0;
            Console.Error.WriteLine("The launcher is not running.");
            return 1;
        }

        // A second start only brings the first one to the front.
        if (Ipc.TrySend("app", Hub.Home)) return 0;

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
