using System.Runtime.InteropServices;
using System.Text;

namespace Nocturne;

/// <summary>
/// The other windows on an X11 desktop, through the standard requests (EWMH) that every window manager
/// understands. Knows nothing on Wayland and Windows, where <see cref="Open"/> returns null.
/// </summary>
public sealed unsafe partial class Desktop
{
    private readonly Lock _gate = new();
    private readonly nint _display, _root;
    private static nint _ours, _keys, _previousHandler;
    private static bool _keyTaken;

    private Desktop(nint display) => (_display, _root) = (display, XDefaultRootWindow(display));

    public static Desktop? Open()
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return null;
        try
        {
            var display = XOpenDisplay(null);
            if (display == 0) return null;
            // A window can close between listing and asking about it. By default Xlib ends the program for that.
            _ours = display;
            _previousHandler = XSetErrorHandler(&OnError);
            return new Desktop(display);
        }
        catch (DllNotFoundException) { return null; }
    }

    /// <summary>Top-level windows that do not belong to this program: no panels, menus or splash screens.</summary>
    public HashSet<nint> AppWindows()
    {
        lock (_gate)
            return [.. Longs(_root, "_NET_CLIENT_LIST").Where(w =>
                Longs(w, "_NET_WM_PID") is not [var pid] || pid != Environment.ProcessId).Where(IsAppWindow)];
    }

    public bool IsFullscreen(nint window)
    {
        lock (_gate) return Longs(window, "_NET_WM_STATE").Contains(Atom("_NET_WM_STATE_FULLSCREEN"));
    }

    /// <summary>Some programs, such as the Xfce settings, are nothing but a dialog.</summary>
    public bool IsDialog(nint window)
    {
        lock (_gate) return Longs(window, "_NET_WM_WINDOW_TYPE").Contains(Atom("_NET_WM_WINDOW_TYPE_DIALOG"));
    }

    public string Describe(nint window)
    {
        lock (_gate) return Encoding.UTF8.GetString(Bytes(window, "WM_CLASS")).TrimEnd('\0').Replace('\0', '.');
    }

    public void MakeFullscreen(nint window) => Send(window, "_NET_WM_STATE", 1, Atom("_NET_WM_STATE_FULLSCREEN"), 0, 2);

    /// <summary>Source 2 marks a request made for the user, which focus stealing prevention lets through.</summary>
    public void Activate(nint window) => Send(window, "_NET_ACTIVE_WINDOW", 2, 0, 0, 0);

    /// <summary>The same as the window's own close button.</summary>
    public void Close(nint window) => Send(window, "_NET_CLOSE_WINDOW", 0, 2, 0, 0);

    /// <summary>Calls back when a key such as Super+H is pressed anywhere, unless another program already has it.</summary>
    public void OnKey(string keys, Action pressed)
    {
        var parts = keys.Split('+', StringSplitOptions.TrimEntries);
        var modifiers = 0u;
        foreach (var part in parts[..^1])
            modifiers |= part.ToLowerInvariant() switch { "shift" => 1u, "ctrl" => 4u, "alt" => 8u, "super" => 64u, _ => 0u };
        var name = parts[^1].Length == 1 ? parts[^1].ToLowerInvariant() : parts[^1];

        var display = XOpenDisplay(null); // of its own, because the thread below blocks on it
        var code = display == 0 ? 0 : XKeysymToKeycode(display, XStringToKeysym(name));
        if (code == 0)
        {
            Log.Write($"there is no key {keys}");
            return;
        }
        _keys = display;
        _keyTaken = false;
        foreach (var locks in new uint[] { 0, 2, 16, 18 }) // Caps Lock and Num Lock count as modifiers
            XGrabKey(display, code, modifiers | locks, _root, 0, 1, 1);
        XSync(display, 0);
        if (_keyTaken) Log.Write($"another program already uses {keys}");
        new Thread(() =>
        {
            var e = stackalloc byte[192]; // XEvent
            while (XNextEvent(display, e) == 0)
                if (*(int*)e == 2) pressed(); // KeyPress
        }) { IsBackground = true, Name = "home key" }.Start();
    }

    private bool IsAppWindow(nint window)
    {
        if (Longs(window, "WM_TRANSIENT_FOR") is [not 0]) return false;
        var types = Longs(window, "_NET_WM_WINDOW_TYPE");
        return types.Length == 0 || types.Contains(Atom("_NET_WM_WINDOW_TYPE_NORMAL")) || types.Contains(Atom("_NET_WM_WINDOW_TYPE_DIALOG"));
    }

    private void Send(nint window, string message, nint a, nint b, nint c, nint d)
    {
        lock (_gate)
        {
            var e = new ClientMessage
            {
                Type = 33, SendEvent = 1, Display = _display, Window = window, MessageType = Atom(message), Format = 32,
                A = a, B = b, C = c, D = d,
            };
            const nint substructureNotifyAndRedirect = (1 << 19) | (1 << 20);
            XSendEvent(_display, _root, 0, substructureNotifyAndRedirect, &e);
            XSync(_display, 0);
        }
    }

    private nint Atom(string name) => XInternAtom(_display, name, 0);

    /// <summary>Xlib hands out 32-bit properties as native longs.</summary>
    private nint[] Longs(nint window, string property) => Read(window, property, 32, (data, count) => new Span<nint>((void*)data, count).ToArray());

    private byte[] Bytes(nint window, string property) => Read(window, property, 8, (data, count) => new Span<byte>((void*)data, count).ToArray());

    private T[] Read<T>(nint window, string property, int format, Func<nint, int, T[]> copy)
    {
        if (XGetWindowProperty(_display, window, Atom(property), 0, 4096, 0, 0, out _, out var actual, out var count, out _, out var data) != 0
            || data == 0) return [];
        try { return actual == format ? copy(data, (int)count) : []; }
        finally { XFree(data); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static int OnError(nint display, nint error)
    {
        if (display == _keys) _keyTaken = true;
        return display == _ours || display == _keys || _previousHandler == 0 ? 0 : ((delegate* unmanaged[Cdecl]<nint, nint, int>)_previousHandler)(display, error);
    }

    /// <summary>XClientMessageEvent, padded to the size of XEvent.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 192)]
    private struct ClientMessage
    {
        public int Type;
        public nuint Serial;
        public int SendEvent;
        public nint Display, Window, MessageType;
        public int Format;
        public nint A, B, C, D, E;
    }

    private const string X11 = "libX11.so.6";
    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)] private static partial nint XOpenDisplay(string? name);
    [LibraryImport(X11)] private static partial nint XDefaultRootWindow(nint display);
    [LibraryImport(X11)] private static partial nint XSetErrorHandler(delegate* unmanaged[Cdecl]<nint, nint, int> handler);
    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)] private static partial nint XInternAtom(nint display, string name, int onlyIfExists);
    [LibraryImport(X11)] private static partial int XSendEvent(nint display, nint window, int propagate, nint mask, void* e);
    [LibraryImport(X11)] private static partial int XSync(nint display, int discard);
    [LibraryImport(X11, StringMarshalling = StringMarshalling.Utf8)] private static partial nuint XStringToKeysym(string name);
    [LibraryImport(X11)] private static partial byte XKeysymToKeycode(nint display, nuint keysym);
    [LibraryImport(X11)] private static partial int XGrabKey(nint display, int code, uint modifiers, nint window, int ownerEvents, int pointerMode, int keyboardMode);
    [LibraryImport(X11)] private static partial int XNextEvent(nint display, void* e);
    [LibraryImport(X11)] private static partial int XFree(nint data);
    [LibraryImport(X11)]
    private static partial int XGetWindowProperty(nint display, nint window, nint property, nint offset, nint length, int delete,
        nint type, out nint actualType, out int actualFormat, out nuint count, out nuint after, out nint data);
}
