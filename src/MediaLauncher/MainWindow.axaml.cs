using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace MediaLauncher;

public sealed partial class MainWindow : Window
{
    private readonly DispatcherTimer _hideSoon = new() { Interval = TimeSpan.FromSeconds(2) };
    private int _tile;

    public MainWindow()
    {
        InitializeComponent();
        // The app's own window appears on top. Hiding only after a moment avoids a flash of empty desktop,
        // and is what brings back an app that was already running behind this window.
        _hideSoon.Tick += (_, _) => { _hideSoon.Stop(); if (Model.AppInFront) Hide(); };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Opened += (_, _) => FocusTile();
    }

    private MainViewModel Model => (MainViewModel)DataContext!;
    private Button[] TileButtons => [.. TileList.GetVisualDescendants().OfType<Button>()];
    private Button[] PowerButtons => [.. PowerItems.Children.OfType<Button>().Where(b => b.IsVisible)];

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is MainViewModel model) model.PropertyChanged += OnModelChanged;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.AppInFront)) return;
        _hideSoon.Stop();
        if (Model.AppInFront)
        {
            _hideSoon.Interval = Model.Resuming ? TimeSpan.FromMilliseconds(1) : TimeSpan.FromSeconds(2);
            _hideSoon.Start();
            return;
        }
        PowerMenu.IsVisible = false;
        Show();
        WindowState = WindowState.FullScreen;
        Activate();
        FocusTile();
    }

    private void FocusTile()
    {
        if (TileButtons is not { Length: > 0 } tiles) { PowerButton.Focus(NavigationMethod.Directional); return; }
        _tile = Math.Clamp(_tile, 0, tiles.Length - 1);
        for (var i = 0; i < tiles.Length; i++) tiles[i].Classes.Set("current", i == _tile);
        tiles[_tile].Focus(NavigationMethod.Directional);
        tiles[_tile].BringIntoView();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        e.Handled = PowerMenu.IsVisible ? PowerMenuKey(e.Key) : HomeKey(e.Key);
    }

    private bool HomeKey(Key key)
    {
        switch (key)
        {
            case Key.Left or Key.Right when !PowerButton.IsFocused:
                _tile += key == Key.Left ? -1 : 1;
                FocusTile();
                return true;
            case Key.Down: PowerButton.Focus(NavigationMethod.Directional); return true;
            case Key.Up: FocusTile(); return true;
            case Key.Space or Key.MediaPlayPause: Model.Send("play-pause"); return true;
            case Key.MediaNextTrack: Model.Send("next"); return true;
            case Key.MediaPreviousTrack: Model.Send("previous"); return true;
            case Key.Delete: Model.StopApp(); return true;
            default: return false;
        }
    }

    private bool PowerMenuKey(Key key)
    {
        switch (key)
        {
            case Key.Up or Key.Down:
                var items = PowerButtons;
                var next = Array.FindIndex(items, b => b.IsFocused) + (key == Key.Up ? -1 : 1);
                items[Math.Clamp(next, 0, items.Length - 1)].Focus(NavigationMethod.Directional);
                return true;
            case Key.Escape or Key.Back or Key.BrowserBack: ClosePowerMenu(); return true;
            default: return false;
        }
    }

    private void OnTileClick(object? sender, RoutedEventArgs e)
    {
        var button = (Button)sender!;
        _tile = Array.IndexOf(TileButtons, button);
        FocusTile();
        Model.Launch((TileViewModel)button.DataContext!);
    }

    private void OnPowerClick(object? sender, RoutedEventArgs e)
    {
        PowerMenu.IsVisible = true;
        PowerButtons[0].Focus(NavigationMethod.Directional);
    }

    private void OnPowerAction(object? sender, RoutedEventArgs e)
    {
        ClosePowerMenu();
        switch (((Button)sender!).Tag)
        {
            case "tv": Model.TvOff(); break;
            case string action: Model.Power(action); break;
        }
    }

    private void ClosePowerMenu()
    {
        PowerMenu.IsVisible = false;
        PowerButton.Focus(NavigationMethod.Directional);
    }
}
