using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using System.Diagnostics;

namespace MqttTester;

/// <summary>
/// Keeps one MQTT connection alive for the lifetime of the host. A single loop owns
/// connect, ping and disconnect, so these never run concurrently (MQTTnet forbids it).
/// </summary>
public sealed class MqttConnectionService : BackgroundService
{
    private readonly MqttConnectionOptions _options;
    private readonly ILogger<MqttConnectionService> _logger;
    private readonly MqttClientOptions _clientOptions;
    private readonly SemaphoreSlim _disconnected = new(0);
    private long _lastPingTicks;

    public MqttConnectionService(IOptions<MqttConnectionOptions> options, ILogger<MqttConnectionService> logger)
    {
        _options = options.Value;
        _logger = logger;
        _clientOptions = BuildClientOptions(_options);

        Client = new MqttClientFactory().CreateMqttClient();
        Client.DisconnectedAsync += OnDisconnectedAsync;
    }

    /// <summary>
    /// Use for publishing and subscribing only; never connect or disconnect it yourself.
    /// Subscribe inside <see cref="IMqttClient.ConnectedAsync"/>, which runs after every
    /// reconnect, so that subscriptions are restored.
    /// </summary>
    public IMqttClient Client { get; }

    public bool IsConnected => Client.IsConnected;

    /// <summary>Time of the last ping the broker answered, or null if there was none yet.</summary>
    public DateTimeOffset? LastSuccessfulPing =>
        Interlocked.Read(ref _lastPingTicks) is var ticks and > 0
            ? new DateTimeOffset(ticks, TimeSpan.Zero)
            : null;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failures = 0;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (await TryConnectAsync(stoppingToken))
                {
                    var connectedAt = Stopwatch.GetTimestamp();
                    await MonitorAsync(stoppingToken);

                    // Reset the backoff only after a stable connection. Otherwise a broker that
                    // accepts and immediately drops us would be hammered with reconnects.
                    if (Stopwatch.GetElapsedTime(connectedAt) >= _options.MaxReconnectDelay)
                    {
                        failures = 0;
                    }
                }

                var delay = GetReconnectDelay(failures++);
                _logger.LogInformation("Reconnecting to MQTT broker in {Delay:0.0}s", delay.TotalSeconds);
                await Task.Delay(delay, stoppingToken);
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        finally
        {
            await DisconnectAsync();
        }
    }

    private async Task<bool> TryConnectAsync(CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(_options.ConnectTimeout);

        try
        {
            var result = await Client.ConnectAsync(_clientOptions, timeout.Token);
            if (result.ResultCode == MqttClientConnectResultCode.Success)
            {
                _logger.LogInformation("Connected to MQTT broker {Host}:{Port}", _options.Host, _options.Port);
                return true;
            }

            // For example wrong credentials. Keep retrying, since it may be fixed on the broker.
            _logger.LogError("MQTT broker {Host}:{Port} rejected the connection: {ResultCode} {Reason}",
                _options.Host, _options.Port, result.ResultCode, result.ReasonString);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not connect to MQTT broker {Host}:{Port}", _options.Host, _options.Port);
        }

        return false;
    }

    /// <summary>Pings every interval; returns as soon as the connection is lost.</summary>
    private async Task MonitorAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            // Wakes early on a disconnect, so a reconnect does not wait for the next ping.
            var signaled = await _disconnected.WaitAsync(_options.PingInterval, stoppingToken);

            if (!Client.IsConnected)
            {
                return;
            }

            if (signaled)
            {
                continue; // Late signal from an earlier connection.
            }

            if (!await TryPingAsync(stoppingToken))
            {
                await DisconnectAsync();
                return;
            }
        }
    }

    private async Task<bool> TryPingAsync(CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(_options.PingTimeout);

        try
        {
            var startedAt = Stopwatch.GetTimestamp();
            await Client.PingAsync(timeout.Token);

            Interlocked.Exchange(ref _lastPingTicks, DateTimeOffset.UtcNow.Ticks);
            _logger.LogInformation("MQTT ping OK in {Elapsed:0.0}ms", Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            return true;
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "MQTT ping failed, the connection will be re-established");
            return false;
        }
    }

    private async Task DisconnectAsync()
    {
        if (!Client.IsConnected)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await Client.DisconnectAsync(new MqttClientDisconnectOptions(), timeout.Token);
        }
        catch (Exception ex)
        {
            // Expected on a dead connection; MQTTnet has closed the socket anyway.
            _logger.LogInformation(ex, "MQTT disconnect was not clean");
        }
    }

    private Task OnDisconnectedAsync(MqttClientDisconnectedEventArgs args)
    {
        if (args.ClientWasConnected)
        {
            _logger.LogInformation(args.Exception, "MQTT connection closed. Reason: {Reason}", args.Reason);
            _disconnected.Release();
        }

        return Task.CompletedTask;
    }

    /// <summary>Exponential backoff with jitter, so many clients don't reconnect in lockstep.</summary>
    private TimeSpan GetReconnectDelay(int failures)
    {
        var exponential = _options.MinReconnectDelay * Math.Pow(2, Math.Min(failures, 16));
        var capped = exponential < _options.MaxReconnectDelay ? exponential : _options.MaxReconnectDelay;
        return capped * (0.5 + Random.Shared.NextDouble() / 2);
    }

    private static MqttClientOptions BuildClientOptions(MqttConnectionOptions options)
    {
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(options.Host, options.Port)
            .WithClientId(options.ClientId)
            .WithKeepAlivePeriod(options.KeepAlivePeriod)
            .WithTimeout(options.ConnectTimeout);

        if (!string.IsNullOrEmpty(options.Username))
        {
            builder.WithCredentials(options.Username, options.Password);
        }

        if (options.UseTls)
        {
            builder.WithTlsOptions(tls => tls.UseTls());
        }

        return builder.Build();
    }

    public override void Dispose()
    {
        base.Dispose();
        Client.DisconnectedAsync -= OnDisconnectedAsync;
        Client.Dispose();
        // _disconnected is not disposed: a late disconnect event may still release it.
    }
}