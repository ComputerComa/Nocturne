using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Nocturne;

/// <summary>
/// The connection for the Home Assistant plugin: a WebSocket over TLS. A caller first sends its token, or the
/// code from the TV to get one. Until then it learns nothing and can do nothing.
/// </summary>
public sealed class LinkServer
{
    public const int Protocol = 1;
    private const int MaxCallers = 16;
    private const int MaxMessage = 4096;
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(10);
    /// <summary>"quit" is not here, because it would end the launcher until someone starts it at the PC.</summary>
    private static readonly string[] Commands =
        ["app", "stop", "media", "seek", "volume", "mute", "power", "tv_power", "tv_input", "tv_volume", "tv_mute"];

    private readonly Hub _hub;
    private readonly LinkStore _store;
    private readonly SemaphoreSlim _callers = new(MaxCallers);
    private int _connected;

    public Pairing Pairing { get; } = new(TimeProvider.System);
    public bool Connected => _connected > 0;
    public bool Paired => _store.Paired;
    /// <summary>The port in use, 0 while there is none.</summary>
    public int Port { get; private set; }
    public event Action? Changed;

    public LinkServer(Hub hub, LinkStore store) => (_hub, _store) = (hub, store);

    public void StartPairing() { Pairing.Start(); Changed?.Invoke(); }
    public void StopPairing() { Pairing.Stop(); Changed?.Invoke(); }

    /// <summary>The address to type into Home Assistant.</summary>
    public static string Address()
    {
        try
        {
            // Sends nothing. It only asks the system which of its addresses leads out.
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(IPAddress.Parse("192.0.2.1"), 9);
            return ((IPEndPoint)socket.LocalEndPoint!).Address.ToString();
        }
        catch (SocketException) { return Environment.MachineName; }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        string? lastError = null;
        while (true)
        {
            try
            {
                using var listener = new TcpListener(IPAddress.Any, _hub.Config.HomeAssistant.Port);
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                lastError = null;
                Log.Write($"waiting for Home Assistant on port {Port}");
                while (true)
                {
                    var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                    if (_callers.Wait(0, CancellationToken.None)) ServeAsync(client, ct).Forget("Home Assistant");
                    else client.Dispose();
                }
            }
            catch (SocketException e)
            {
                // Such as a port that another program has. The home screen works without this.
                if (e.Message != lastError) Log.Write($"Home Assistant port: {e.Message}");
                lastError = e.Message;
            }
            finally { Port = 0; }
            await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using var _ = client;
            client.NoDelay = true;
            await using var tls = new SslStream(client.GetStream());
            using var hello = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hello.CancelAfter(HelloTimeout);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _store.Certificate }, hello.Token).ConfigureAwait(false);
            if (await UpgradeAsync(tls, hello.Token).ConfigureAwait(false) is not { } socket) return;
            using (socket)
            {
                var first = await ReceiveAsync(socket, hello.Token).ConfigureAwait(false);
                if (first?["type"]?.GetValue<string>() == "pair") await PairAsync(socket, first, hello.Token).ConfigureAwait(false);
                else if (first?["type"]?.GetValue<string>() == "auth" && Text(first, "token") is var token && _store.Knows(token))
                    await new Session(this, socket, token).RunAsync(ct).ConfigureAwait(false);
                else await SendAsync(socket, new() { ["type"] = "error", ["error"] = "not_paired" }, hello.Token).ConfigureAwait(false);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, hello.Token).ConfigureAwait(false);
            }
        }
        // Lost connections, and strangers that speak something else. Neither is worth a line in the log.
        catch (Exception e) when (e is IOException or WebSocketException or System.Security.Authentication.AuthenticationException
            or OperationCanceledException or JsonException or InvalidOperationException or ObjectDisposedException) { }
        finally { _callers.Release(); }
    }

    private async Task PairAsync(WebSocket socket, JsonObject message, CancellationToken ct)
    {
        var error = Pairing.Try(Text(message, "code"));
        Changed?.Invoke();
        if (error is not null)
        {
            Log.Write($"Home Assistant pairing refused: {error}");
            await SendAsync(socket, new() { ["type"] = "error", ["error"] = error }, ct).ConfigureAwait(false);
            return;
        }
        Log.Write("paired with Home Assistant");
        await SendAsync(socket, new() { ["type"] = "paired", ["token"] = _store.NewToken(), ["id"] = _store.Id, ["name"] = Name }, ct).ConfigureAwait(false);
        Changed?.Invoke();
    }

    private string Name => _hub.Config.HomeAssistant.Name is { Length: > 0 } name ? name : Environment.MachineName;

    /// <summary>One Home Assistant that showed a good token.</summary>
    private sealed class Session(LinkServer server, WebSocket socket, string token)
    {
        private readonly SemaphoreSlim _sending = new(1, 1);
        private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        private Hub Hub => server._hub;

        public async Task RunAsync(CancellationToken stop)
        {
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(stop);
            void Push() => _changes.Writer.TryWrite(true);
            Hub.Apps.Changed += Push;
            Hub.Media.Changed += Push;
            Hub.Volume.Changed += Push;
            Hub.Artwork.Changed += Push;
            Hub.Tv.Changed += Push;
            Interlocked.Increment(ref server._connected);
            server.Changed?.Invoke();
            try
            {
                await SendAsync(new()
                {
                    ["type"] = "hello", ["protocol"] = Protocol, ["id"] = server._store.Id, ["name"] = server.Name,
                    ["version"] = typeof(LinkServer).Assembly.GetName().Version!.ToString(3),
                }, ended.Token).ConfigureAwait(false);
                Push();
                var pushing = PushAsync(ended);
                while (await ReceiveAsync(socket, ended.Token).ConfigureAwait(false) is { } message)
                {
                    if (Text(message, "type") == "forget")
                    {
                        server._store.Forget(token);
                        Log.Write("Home Assistant removed this PC");
                        break;
                    }
                    // Not awaited, so that "Home" can cancel an app that is still starting.
                    if (Text(message, "type") == "command") RunCommandAsync(message, ended.Token).Forget("command");
                }
                await ended.CancelAsync().ConfigureAwait(false);
                await pushing.ConfigureAwait(false);
            }
            finally
            {
                Hub.Apps.Changed -= Push;
                Hub.Media.Changed -= Push;
                Hub.Volume.Changed -= Push;
                Hub.Artwork.Changed -= Push;
                Hub.Tv.Changed -= Push;
                Interlocked.Decrement(ref server._connected);
                server.Changed?.Invoke();
            }
        }

        private async Task PushAsync(CancellationTokenSource ended)
        {
            try
            {
                string? sentArt = null;
                await foreach (var _ in _changes.Reader.ReadAllAsync(ended.Token).ConfigureAwait(false))
                {
                    // The picture goes first, so that it is there when the state mentions it.
                    var art = Hub.Artwork.Current;
                    if (art is not null && art.Id != sentArt)
                        await SendAsync(art.Bytes, WebSocketMessageType.Binary, ended.Token).ConfigureAwait(false);
                    sentArt = art?.Id;
                    await SendAsync(new() { ["type"] = "state", ["state"] = Hub.Snapshot(art) }, ended.Token).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException)
            {
                await ended.CancelAsync().ConfigureAwait(false);
            }
        }

        private async Task RunCommandAsync(JsonObject message, CancellationToken ct)
        {
            string? error = null;
            var (command, value) = (Text(message, "command"), Text(message, "value"));
            try
            {
                if (!Commands.Contains(command) || (command == "power" && !Hub.PowerActions.Contains(value)))
                    throw new ArgumentException($"{command} {value} is not allowed");
                await Hub.ExecuteAsync(command, value).ConfigureAwait(false);
                if (command == "app") error = Hub.Apps.Error;
            }
            catch (Exception e)
            {
                Log.Write($"{command}: {e.Message}");
                error = e.Message;
            }
            try { await SendAsync(new() { ["type"] = "result", ["id"] = message["id"]?.DeepClone(), ["error"] = error }, ct).ConfigureAwait(false); }
            catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException) { }
            _changes.Writer.TryWrite(true); // puts Home Assistant right if the command failed
        }

        private Task SendAsync(JsonObject message, CancellationToken ct) =>
            SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, ct);

        private async Task SendAsync(byte[] bytes, WebSocketMessageType type, CancellationToken ct)
        {
            await _sending.WaitAsync(ct).ConfigureAwait(false);
            try { await socket.SendAsync(bytes, type, endOfMessage: true, ct).ConfigureAwait(false); }
            finally { _sending.Release(); }
        }
    }

    private static string Text(JsonObject message, string key) => message[key] is JsonValue v && v.TryGetValue<string>(out var text) ? text : "";

    private static Task SendAsync(WebSocket socket, JsonObject message, CancellationToken ct) =>
        socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, endOfMessage: true, ct);

    /// <summary>Null when the other side closed. Throws when it sends something else than small JSON objects.</summary>
    private static async Task<JsonObject?> ReceiveAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[MaxMessage];
        var length = 0;
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer.AsMemory(length), ct).ConfigureAwait(false);
            if (part.MessageType == WebSocketMessageType.Close) return null;
            length += part.Count;
            if (part.EndOfMessage) return JsonNode.Parse(buffer.AsSpan(0, length)) as JsonObject ?? throw new JsonException("not an object");
            if (length == buffer.Length) throw new JsonException("too long");
        }
    }

    /// <summary>The HTTP request that starts a WebSocket (RFC 6455, section 4.2). Null if it is anything else.</summary>
    private static async Task<WebSocket?> UpgradeAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[8192];
        var length = 0;
        // The other side waits for the answer, so nothing that comes after the request can end up in here.
        while (!buffer.AsSpan(0, length).EndsWith("\r\n\r\n"u8))
        {
            var read = length == buffer.Length ? 0 : await stream.ReadAsync(buffer.AsMemory(length), ct).ConfigureAwait(false);
            if (read == 0) return null;
            length += read;
        }
        var lines = Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n");
        var headers = lines.Skip(1).Select(l => l.Split(':', 2)).Where(h => h.Length == 2)
            .GroupBy(h => h[0].Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First()[1].Trim(), StringComparer.OrdinalIgnoreCase);
        // Browsers always send Origin. Refusing it keeps web pages from trying codes.
        if (!lines[0].StartsWith("GET /nocturne HTTP/1.1", StringComparison.Ordinal) || headers.ContainsKey("Origin")
            || !headers.TryGetValue("Sec-WebSocket-Key", out var key))
        {
            await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), ct).ConfigureAwait(false);
            return null;
        }
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"), ct).ConfigureAwait(false);
        return WebSocket.CreateFromStream(stream, new WebSocketCreationOptions
        {
            IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(20), KeepAliveTimeout = TimeSpan.FromSeconds(20),
        });
    }
}
