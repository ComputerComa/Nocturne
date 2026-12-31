using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace MediaLauncher;

public sealed class App : Application
{
    private readonly List<PosixSignalRegistration> _signals = [];

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) Start(desktop);
        base.OnFrameworkInitializationCompleted();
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

        var hub = new Hub(config, Tv.Create(config.Tv), new Media());
        var mqtt = config.Mqtt.Host.Length > 0 ? new MqttBridge(hub) : null;
        var stop = new CancellationTokenSource();

        foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT })
            _signals.Add(PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true;
                Dispatcher.UIThread.Post(() => desktop.Shutdown());
            }));
        desktop.Exit += (_, _) =>
        {
            stop.Cancel();
            // Off the UI thread, which is blocked here until both are done.
            Task.Run(() => Task.WhenAll(hub.Apps.StopAsync(), mqtt?.StopAsync() ?? Task.CompletedTask)).Wait(TimeSpan.FromSeconds(6));
            hub.Dispose();
        };

        desktop.MainWindow = new MainWindow { DataContext = new MainViewModel(hub, mqtt, problem) };
        hub.Start();
        mqtt?.Start(stop.Token);
        Ipc.ListenAsync(hub, stop.Token).Forget("command line");
    }
}
