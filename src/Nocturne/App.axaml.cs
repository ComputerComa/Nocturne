using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Nocturne;

public sealed class App : Application
{
    private readonly List<PosixSignalRegistration> _signals = [];

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) Start(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    private static LinkServer? OpenLink(Hub hub)
    {
        if (!hub.Config.HomeAssistant.Enabled) return null;
        try { return new(hub, new LinkStore(LinkStore.DefaultFolder)); }
        catch (Exception e)
        {
            // The home screen is worth more than the connection.
            Log.Write($"no Home Assistant connection: {e.Message}");
            return null;
        }
    }

    private void Start(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var config = Config.Default;
        string? problem = null;
        try { config = Config.Load(Config.DefaultPath); }
        catch (Exception e)
        {
            problem = $"Using default settings, because {Config.DefaultPath} can't be used: {e.Message}";
            Log.Write(problem);
        }

        var hub = new Hub(config, Tv.Create(config.Tv), new Media(), Desktop.Open());
        var link = OpenLink(hub);
        var stop = new CancellationTokenSource();

        foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT })
            _signals.Add(PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true;
                // Not 0, so that the session script starts it again. "nocturne quit" ends it for good.
                Dispatcher.UIThread.Post(() => desktop.Shutdown(143));
            }));
        hub.QuitRequested += () => Dispatcher.UIThread.Post(() => desktop.Shutdown());
        desktop.Exit += (_, _) =>
        {
            stop.Cancel();
            // Off the UI thread, which is blocked here until it is done.
            Task.Run(hub.Apps.StopAsync).Wait(TimeSpan.FromSeconds(6));
            hub.Dispose();
        };

        // A bug in one handler should not take the whole screen down.
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Write($"screen: {e.Exception}");
            e.Handled = true;
        };
        desktop.MainWindow = new MainWindow { DataContext = new MainViewModel(hub, link, problem) };
        hub.Start();
        link?.RunAsync(stop.Token).Forget("Home Assistant");
        Ipc.ListenAsync(hub, stop.Token).Forget("command line");
    }
}
