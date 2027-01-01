using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Nocturne;

public enum NavAction { Up, Down, Left, Right, Select, Back, PlayPause, CloseApp, Previous, Next, Menu }

public sealed partial class MainWindow : Window
{
    private static readonly Cursor Hidden = new(StandardCursorType.None);
    private readonly DispatcherTimer _hidePointer = new() { Interval = TimeSpan.FromSeconds(3) };
    private Point? _pointer;
    private int _tile;

    public MainWindow()
    {
        InitializeComponent();
        _hidePointer.Tick += (_, _) => { _hidePointer.Stop(); Cursor = Hidden; };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
        Opened += (_, _) => FocusTile();
    }

    private MainViewModel Model => (MainViewModel)DataContext!;
    private Button[] TileButtons => [.. TileList.GetVisualDescendants().OfType<Button>()];
    private Button[] SystemButtons => [.. SystemItems.Children.OfType<Button>().Where(b => b.IsVisible)];

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainViewModel model) return;
        model.PropertyChanged += OnModelChanged;
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.Covered)) return;
        if (Model.Covered)
        {
            Hide();
            return;
        }
        SystemMenu.IsVisible = false;
        Show();
        WindowState = WindowState.FullScreen;
        Activate();
        // Window managers may refuse a program that raises itself, so also ask in the user's name.
        if (TryGetPlatformHandle() is { HandleDescriptor: "XID" } handle) Model.Desktop?.Activate(handle.Handle);
        FocusTile();
    }

    private void FocusTile()
    {
        if (TileButtons is not { Length: > 0 } tiles) { SystemButton.Focus(NavigationMethod.Directional); return; }
        _tile = Math.Clamp(_tile, 0, tiles.Length - 1);
        for (var i = 0; i < tiles.Length; i++) tiles[i].Classes.Set("current", i == _tile);
        tiles[_tile].Focus(NavigationMethod.Directional);
        // With the width it is about to have, and room for a glimpse of the tiles on both sides.
        tiles[_tile].BringIntoView(new Rect(-96, 0, 784 + 192, tiles[_tile].Bounds.Height));
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        NavAction? action = e.Key switch
        {
            Key.Up => NavAction.Up,
            Key.Down => NavAction.Down,
            Key.Left => NavAction.Left,
            Key.Right => NavAction.Right,
            Key.Enter or Key.Select => NavAction.Select,
            Key.Escape or Key.Back or Key.BrowserBack => NavAction.Back,
            Key.Space or Key.MediaPlayPause => NavAction.PlayPause,
            Key.MediaNextTrack => NavAction.Next,
            Key.MediaPreviousTrack => NavAction.Previous,
            Key.Delete => NavAction.CloseApp,
            Key.Apps => NavAction.Menu,
            _ => null,
        };
        if (action is not { } a) return;
        Act(a);
        e.Handled = true;
    }

    /// <summary>What a key does on this screen.</summary>
    private void Act(NavAction action)
    {
        Cursor = Hidden;
        Model.DismissNotice();
        if (Model.PairingCode.Length > 0)
        {
            if (action is NavAction.Back or NavAction.Select) Model.StopPairing();
            return;
        }
        if (SystemMenu.IsVisible)
        {
            switch (action)
            {
                case NavAction.Up or NavAction.Down:
                    var items = SystemButtons;
                    var next = Array.FindIndex(items, b => b.IsFocused) + (action == NavAction.Up ? -1 : 1);
                    items[Math.Clamp(next, 0, items.Length - 1)].Focus(NavigationMethod.Directional);
                    break;
                case NavAction.Select: Press(); break;
                case NavAction.Back or NavAction.Menu: CloseSystemMenu(); break;
            }
            return;
        }
        switch (action)
        {
            case NavAction.Left or NavAction.Right when !SystemButton.IsFocused:
                _tile += action == NavAction.Left ? -1 : 1;
                FocusTile();
                break;
            case NavAction.Down: SystemButton.Focus(NavigationMethod.Directional); break;
            case NavAction.Up: FocusTile(); break;
            case NavAction.Select: Press(); break;
            case NavAction.Back: Model.CancelStart(); FocusTile(); break;
            case NavAction.Menu: OpenSystemMenu(); break;
            case NavAction.PlayPause: Model.Send("play-pause"); break;
            case NavAction.Next: Model.Send("next"); break;
            case NavAction.Previous: Model.Send("previous"); break;
            case NavAction.CloseApp: Model.StopApp(); break;
        }
    }

    private void Press()
    {
        if (FocusManager?.GetFocusedElement() is Button button) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        else FocusTile();
    }

    /// <summary>The mouse selects what it points at, and is only visible while it moves.</summary>
    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var position = e.GetPosition(this);
        var before = _pointer;
        _pointer = position;
        // A window that opens under a resting mouse gets this event too.
        if (before is null || before == position) return;
        Cursor = Cursor.Default;
        _hidePointer.Stop();
        _hidePointer.Start();
        if ((e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not { IsFocused: false } button) return;
        var tile = Array.IndexOf(TileButtons, button);
        if (tile < 0) button.Focus(NavigationMethod.Directional);
        else
        {
            _tile = tile;
            FocusTile();
        }
    }

    private void OnTileClick(object? sender, RoutedEventArgs e)
    {
        var button = (Button)sender!;
        _tile = Array.IndexOf(TileButtons, button);
        FocusTile();
        Model.Launch((TileViewModel)button.DataContext!);
    }

    private void OnSystemClick(object? sender, RoutedEventArgs e) => OpenSystemMenu();

    private void OpenSystemMenu()
    {
        SystemMenu.IsVisible = true;
        SystemButtons[0].Focus(NavigationMethod.Directional);
    }

    private void OnPairingClick(object? sender, RoutedEventArgs e) => Model.StopPairing();

    private void OnSystemAction(object? sender, RoutedEventArgs e)
    {
        CloseSystemMenu();
        switch (((Button)sender!).Tag)
        {
            case "settings": Model.OpenSettings(); break;
            case "desktop": Model.ShowDesktop(); break;
            case "pair": Model.StartPairing(); break;
            case "tv": Model.TvOff(); break;
            case string action: Model.Power(action); break;
        }
    }

    private void CloseSystemMenu()
    {
        SystemMenu.IsVisible = false;
        SystemButton.Focus(NavigationMethod.Directional);
    }
}
