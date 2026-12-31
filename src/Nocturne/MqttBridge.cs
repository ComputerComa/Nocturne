using System.Threading.Channels;
using MQTTnet;
using MQTTnet.Protocol;

namespace Nocturne;

/// <summary>Publishes state to Home Assistant and runs the commands it sends.</summary>
public sealed class MqttBridge
{
    private readonly Hub _hub;
    private readonly Discovery _topics;
    private readonly IMqttClient _client = new MqttClientFactory().CreateMqttClient();
    private readonly Channel<(string Command, string Value)> _commands = Channel.CreateUnbounded<(string, string)>();
    private readonly Channel<bool> _publish = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private bool _announce;
    private string? _sentArt;

    public bool Connected { get; private set; }
    public event Action? Changed;

    public MqttBridge(Hub hub)
    {
        _hub = hub;
        _topics = new(hub.Config, hub.Media.Available, hub.Tv.Enabled);
        _client.ApplicationMessageReceivedAsync += OnMessage;
        _client.DisconnectedAsync += _ => { SetConnected(false); return Task.CompletedTask; };
        hub.Apps.Changed += RequestPublish;
        hub.Media.Changed += RequestPublish;
        hub.Tv.Changed += RequestPublish;
        hub.Volume.Changed += RequestPublish;
        hub.Artwork.Changed += RequestPublish;
    }

    public void Start(CancellationToken ct)
    {
        RunCommandsAsync(ct).Forget("commands");
        PublishAsync(ct).Forget("publishing");
        StayConnectedAsync(ct).Forget("MQTT");
    }

    /// <summary>A clean disconnect does not trigger the last will, so say goodbye first.</summary>
    public async Task StopAsync()
    {
        if (!_client.IsConnected) return;
        await SendAsync(_topics.Availability, "offline").ConfigureAwait(false);
        await _client.DisconnectAsync().ConfigureAwait(false);
    }

    private async Task StayConnectedAsync(CancellationToken ct)
    {
        var mqtt = _hub.Config.Mqtt;
        var options = new MqttClientOptionsBuilder()
            .WithClientId($"nocturne-{mqtt.DeviceId}")
            .WithTcpServer(mqtt.Host, mqtt.Port)
            .WithTlsOptions(o => o.UseTls(mqtt.Tls))
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30))
            .WithWillTopic(_topics.Availability).WithWillPayload("offline").WithWillRetain();
        if (mqtt.Username.Length > 0) options.WithCredentials(mqtt.Username, mqtt.Password);
        var built = options.Build();

        string? lastError = null;
        while (true)
        {
            if (!_client.IsConnected)
            {
                try
                {
                    await _client.ConnectAsync(built, ct).ConfigureAwait(false);
                    await _client.SubscribeAsync(_topics.CommandPrefix + "+", MqttQualityOfServiceLevel.AtLeastOnce, ct).ConfigureAwait(false);
                    await _client.SubscribeAsync(_topics.BirthTopic, MqttQualityOfServiceLevel.AtLeastOnce, ct).ConfigureAwait(false);
                    lastError = null;
                    Log.Write($"MQTT connected to {mqtt.Host}");
                    Announce();
                    SetConnected(true);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    if (e.Message != lastError) Log.Write($"MQTT: {e.Message}");
                    lastError = e.Message;
                }
            }
            await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        }
    }

    private Task OnMessage(MqttApplicationMessageReceivedEventArgs e)
    {
        var message = e.ApplicationMessage;
        var value = message.ConvertPayloadToString() ?? "";
        if (message.Topic == _topics.BirthTopic)
        {
            if (value == "online") Announce();
        }
        // A retained command would run again on every connect, and "shutdown" must never do that.
        else if (!message.Retain && message.Topic.StartsWith(_topics.CommandPrefix))
        {
            var command = message.Topic[_topics.CommandPrefix.Length..];
            if (command != "quit" && (command != "power" || _hub.Config.RemotePower)) _commands.Writer.TryWrite((command, value));
        }
        return Task.CompletedTask;
    }

    private async Task RunCommandsAsync(CancellationToken ct)
    {
        await foreach (var (command, value) in _commands.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            try { await _hub.ExecuteAsync(command, value).ConfigureAwait(false); }
            catch (Exception e) { Log.Write($"{command}: {e.Message}"); }
            RequestPublish(); // puts Home Assistant right if the command failed
        }
    }

    private void Announce()
    {
        _announce = true;
        RequestPublish();
    }

    private void RequestPublish() => _publish.Writer.TryWrite(true);

    private async Task PublishAsync(CancellationToken ct)
    {
        await foreach (var _ in _publish.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            if (!_client.IsConnected) continue;
            try
            {
                if (_announce)
                {
                    _announce = false;
                    await SendAsync(_topics.Topic, _topics.Payload().ToJsonString(), retain: false).ConfigureAwait(false);
                    await SendAsync(_topics.Availability, "online").ConfigureAwait(false);
                    await SendAsync(_topics.PlayerInfo, _topics.InfoJson()).ConfigureAwait(false);
                    _sentArt = null;
                }
                // The picture goes first, so that it is there when the state mentions it.
                var art = _hub.Artwork.Current;
                if (_sentArt != (art?.Id ?? ""))
                {
                    await _client.PublishBinaryAsync(_topics.PlayerArt, art?.Bytes ?? [], MqttQualityOfServiceLevel.AtLeastOnce, retain: true, ct).ConfigureAwait(false);
                    _sentArt = art?.Id ?? "";
                }
                await SendAsync(_topics.PlayerState, _hub.Snapshot(art).ToJsonString()).ConfigureAwait(false);
                await SendAsync(_topics.AppState, _hub.CurrentApp).ConfigureAwait(false);
                if (_hub.Media.Available) await SendAsync(_topics.MediaState, Discovery.MediaJson(_hub.Media.State)).ConfigureAwait(false);
                if (_hub.Tv.Enabled)
                {
                    await SendAsync(_topics.TvState, Discovery.TvJson(_hub.Tv.State)).ConfigureAwait(false);
                    await SendAsync(_topics.TvAvailability, _hub.Tv.State.Available ? "online" : "offline").ConfigureAwait(false);
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested) { Log.Write($"MQTT publish: {e.Message}"); }
        }
    }

    private Task SendAsync(string topic, string payload, bool retain = true) =>
        _client.PublishStringAsync(topic, payload, MqttQualityOfServiceLevel.AtLeastOnce, retain);

    private void SetConnected(bool connected)
    {
        if (Connected == connected) return;
        Connected = connected;
        Changed?.Invoke();
    }
}
