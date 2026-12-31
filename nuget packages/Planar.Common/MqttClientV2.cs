using CloudNative.CloudEvents;
using CloudNative.CloudEvents.NewtonsoftJson;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Protocol;
using Newtonsoft.Json;
using Planar.Job;
using SecurityDriven;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Common;

internal record OutboxMessage(string FireInstanceId, MqttQualityOfServiceLevel Qos, byte[] Bytes);

/// <summary>
/// Thrown by <see cref="MqttClient.PublishAsync{T}"/> when the broker did not confirm the message.
/// After a timeout or a lost connection the message may still have been delivered.
/// </summary>
public sealed class MqttPublishException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>Thrown by <see cref="MqttClient.HealthCheck"/> when there is no healthy connection.</summary>
public sealed class MqttUnhealthyException(string message, Exception? innerException = null)
    : Exception(message, innerException);

internal sealed class MqttConnectionOptions
{
    /// <summary>
    /// Must be unique per running instance: a broker drops the existing connection
    /// when a second client connects with the same id.
    /// </summary>
    public string ClientId { get; set; } = $"{Environment.MachineName}-{Guid.NewGuid():N}";

    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(15);
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>MQTTnet's own keep-alive. It finds dead connections between health checks.</summary>
    public TimeSpan KeepAlivePeriod { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromMinutes(1);
    public TimeSpan MinReconnectDelay { get; set; } = TimeSpan.FromSeconds(1);
    public string? Password { get; set; }

    /// <summary>How often <see cref="MqttConnectionService"/> runs the health check.</summary>
    public TimeSpan PingInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>How long a health check waits for the broker's ping response.</summary>
    public TimeSpan PingTimeout { get; set; } = TimeSpan.FromSeconds(10);

    public int Port { get; set; } = 206;

    /// <summary>How long a publish waits for the broker to confirm the message.</summary>
    public TimeSpan PublishTimeout { get; set; } = TimeSpan.FromSeconds(10);

    public string? Username { get; set; }
    public bool UseTls { get; set; }
}

/// <summary>
/// Holds one MQTT connection and keeps it alive from <see cref="Start"/> until it is disposed.
/// A single loop owns connect and disconnect, so these never run concurrently (MQTTnet forbids it).
/// </summary>
internal sealed partial class PlanarMqttClient : IAsyncDisposable
{
    private const int MaxPublishAttempts = 3;
    private const string Source = "https://planar.me";

    private static readonly JsonSerializerSettings _jsonSerializerSettings = new()
    {
        TypeNameHandling = TypeNameHandling.Auto,
        NullValueHandling = NullValueHandling.Ignore,
        DefaultValueHandling = DefaultValueHandling.Ignore,
        Formatting = Formatting.None,
    };

    private readonly MqttClientOptions _clientOptions;
    private readonly JsonEventFormatter _formatter = new(JsonSerializer.Create(_jsonSerializerSettings));

    private readonly object _lifecycleLock = new();
    private readonly ILogger? _logger;
    private readonly MqttConnectionOptions _options;
    private readonly Task _publishLoop;
    private readonly BlockingCollection<OutboxMessage> _publishQueue = [];

    private readonly CancellationTokenSource _stopping = new();

    // Wakes the loop when the connection dropped or a health check failed.
    private readonly SemaphoreSlim _wakeUp = new(0);

    private volatile int _connectionId;
    private bool _disposed;
    private Task? _loop;
    private volatile int _unhealthyConnectionId;

    public PlanarMqttClient(MqttConnectionOptions options, ILogger? logger)
    {
        _options = options;
        _logger = logger;
        _clientOptions = BuildClientOptions(_options);

        Client = new MqttClientFactory().CreateMqttClient();
        Client.DisconnectedAsync += OnDisconnectedAsync;
        _publishLoop = HandlePublishQueue(_stopping.Token);
    }

    /// <summary>
    /// Use for publishing and subscribing only; never connect or disconnect it yourself.
    /// Subscribe inside <see cref="IMqttClient.ConnectedAsync"/>, which runs after every
    /// reconnect, so that subscriptions are restored.
    /// </summary>
    public IMqttClient Client { get; }

    public bool IsConnected => Client.IsConnected;

    /// <summary>Stops the loop and disconnects cleanly. The DI container calls this on shutdown.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        await _stopping.CancelAsync();

        if (_loop is not null)
        {
            await _loop;
        }

        Client.DisconnectedAsync -= OnDisconnectedAsync;
        var options = new MqttClientDisconnectOptions
        {
            Reason = MqttClientDisconnectOptionsReason.NormalDisconnection,
        };
        await Client.DisconnectAsync(options, CancellationToken.None);
        Client.Dispose();
        _stopping.Dispose();
        // _wakeUp is not disposed: a late disconnect event may still release it.
    }

    public void EnqueueMessage(string fireInstanceId, MessageBrokerChannels channel, MqttQualityOfServiceLevel qos)
    {
        EnqueueMessage(fireInstanceId, channel, qos, string.Empty);
    }

    public void EnqueueMessage(string fireInstanceId, MessageBrokerChannels channel, MqttQualityOfServiceLevel qos, object? message)
    {
        if (_publishQueue.IsAddingCompleted) { return; } // The client is stopping.

        const int addTimeout = 3_000;
        var bytes = SerializeMessage(fireInstanceId, channel, message);
        var outboxMessage = new OutboxMessage(fireInstanceId, qos, bytes);

        try
        {
            _publishQueue.TryAdd(outboxMessage, addTimeout, _stopping.Token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            // The client stopped (InvalidOperationException includes ObjectDisposedException). Drop the message.
        }
    }

    /// <summary>
    /// Pings the broker and returns if it answers in time. Otherwise throws, and a broken
    /// connection is replaced in the background. Safe to call from any thread.
    /// </summary>
    /// <exception cref="MqttUnhealthyException">There is no healthy connection.</exception>
    public async Task HealthCheck(CancellationToken cancellationToken = default)
    {
        var connectionId = _connectionId;

        if (!Client.IsConnected)
        {
            throw new MqttUnhealthyException(
                $"Not connected to MQTT broker {_options.Host}:{_options.Port}; reconnecting in the background.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.PingTimeout);

        try
        {
            await Client.PingAsync(timeout.Token);
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested)
        {
            // MQTTnet reports a cancellation as a timeout.
            throw new OperationCanceledException("The operation was canceled.", ex, cancellationToken);
        }
        catch (Exception ex)
        {
            // The id makes sure a late failure cannot close a newer, healthy connection.
            _unhealthyConnectionId = connectionId;
            _wakeUp.Release();

            throw new MqttUnhealthyException(
                $"MQTT broker {_options.Host}:{_options.Port} did not answer the ping.", ex);
        }
    }

    public Task PublishMessageAsync(string fireInstanceId, MessageBrokerChannels channel, MqttQualityOfServiceLevel qos)
    {
        return PublishMessageAsync(fireInstanceId, channel, qos, string.Empty);
    }

    public Task PublishMessageAsync(string fireInstanceId, MessageBrokerChannels channel, MqttQualityOfServiceLevel qos, object? message)
    {
        var bytes = SerializeMessage(fireInstanceId, channel, message);
        return PublishInnerAsync(fireInstanceId, bytes, qos, cancellationToken: _stopping.Token);
    }

    public async Task SafeStopAsync(string fireInstanceId)
    {
        try
        {
            await StopAsync(fireInstanceId);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Fail to stop MQTT client with fire instance id {FireInstanceId}", fireInstanceId);
        }
    }

    /// <summary>
    /// Starts connecting in the background and returns immediately. Extra calls do nothing.
    /// Attach event handlers to <see cref="Client"/> before calling this.
    /// </summary>
    public void Start()
    {
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _loop ??= Task.Run(() => RunAsync(_stopping.Token), _stopping.Token);
        }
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

    private static CloudEvent CreateCloudEvent(string fireInstanceId, MessageBrokerChannels channel, object? message)
    {
        var cloudEvent = new CloudEvent
        {
            Id = FastGuid.UUID.CreateVersion7().ToString("N"), // Must be unique per message: the broker ignores an id it already handled.
            Type = channel.ToString(),
            Time = DateTimeOffset.UtcNow,
            DataContentType = System.Net.Mime.MediaTypeNames.Application.Json,
            Data = message,
            Subject = fireInstanceId,
            Source = new Uri(Source),
        };

        return cloudEvent;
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
            _logger?.LogDebug(ex, "MQTT disconnect was not clean");
        }
    }

    /// <summary>Exponential backoff with jitter, so many clients don't reconnect in lockstep.</summary>
    private TimeSpan GetReconnectDelay(int failures)
    {
        var exponential = _options.MinReconnectDelay * Math.Pow(2, Math.Min(failures, 16));
        var capped = exponential < _options.MaxReconnectDelay ? exponential : _options.MaxReconnectDelay;
        return capped * (0.5 + Random.Shared.NextDouble() / 2);
    }

    private async Task HandlePublishQueue(CancellationToken stoppingToken)
    {
        await Task.Yield(); // Avoid running synchronously on the caller's thread.
        while (!stoppingToken.IsCancellationRequested)
        {
            OutboxMessage? message = null;
            try
            {
                message = _publishQueue.Take(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
            catch (InvalidOperationException)
            {
                return; // The queue is empty and no more messages will be added.
            }
            if (message is not null)
            {
                try
                {
                    await PublishInnerAsync(message.FireInstanceId, message.Bytes, message.Qos, cancellationToken: stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    _logger?.LogError(ex, "Could not publish MQTT message to topic '{Topic}'", message.FireInstanceId);
                    await Task.Delay(1_000, stoppingToken); // Avoid a tight loop if the broker is down.
                }
            }
        }
    }

    private Task OnDisconnectedAsync(MqttClientDisconnectedEventArgs args)
    {
        if (args.ClientWasConnected)
        {
            _logger?.LogInformation(args.Exception, "MQTT connection closed. Reason: {Reason}", args.Reason);
        }

        _wakeUp.Release();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Serializes <paramref name="message"/> to UTF-8 JSON and publishes it. With the default QoS
    /// it returns once the broker confirmed the message. Safe to call from any thread.
    /// A failed publish is retried, up to <see cref="MaxPublishAttempts"/> attempts in total, so a
    /// message may be delivered more than once. Cancellation is never retried.
    /// </summary>
    /// <exception cref="MqttPublishException">The broker did not confirm the message in any attempt.</exception>
    private async Task PublishInnerAsync(
        string topic,
        byte[] bytes,
        MqttQualityOfServiceLevel qos,
        bool retain = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);

        // Outside the retry loop, since an invalid message fails the same way every time.
        var mqttMessage = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(bytes)
            .WithQualityOfServiceLevel(qos)
            .WithRetainFlag(retain)
            .Build();

#pragma warning disable S1994 // "for" loop increment clauses should modify the loops' counters
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await PublishOnceAsync(mqttMessage, cancellationToken);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && attempt < MaxPublishAttempts)
            {
                // Gives the background loop time to reconnect: 1s, then 2s.
                var delay = TimeSpan.FromSeconds(attempt);
                _logger?.LogWarning(ex,
                    "Publish to MQTT topic '{Topic}' failed (attempt {Attempt}/{MaxAttempts}). Retrying in {Delay}s",
                    topic, attempt, MaxPublishAttempts, delay.TotalSeconds);
                await Task.Delay(delay, cancellationToken);
            }
        }
#pragma warning restore S1994 // "for" loop increment clauses should modify the loops' counters
    }

    /// <summary>
    /// Makes a single publish attempt. Throws <see cref="OperationCanceledException"/> only when
    /// <paramref name="cancellationToken"/> is canceled; a publish timeout is a <see cref="MqttPublishException"/>.
    /// </summary>
    private async Task PublishOnceAsync(MqttApplicationMessage mqttMessage, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.PublishTimeout);

        MqttClientPublishResult result;
        try
        {
            result = await Client.PublishAsync(mqttMessage, timeout.Token);
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested)
        {
            // MQTTnet reports a cancellation as a timeout.
            throw new OperationCanceledException("The operation was canceled.", ex, cancellationToken);
        }
        catch (Exception ex)
        {
            throw new MqttPublishException($"Could not publish to MQTT topic '{mqttMessage.Topic}'.", ex);
        }

        if (!result.IsSuccess)
        {
            throw new MqttPublishException(
                $"MQTT broker rejected the message to topic '{mqttMessage.Topic}': {result.ReasonCode} {result.ReasonString}");
        }
    }

    /// <summary>Connects, waits until the connection breaks, then starts over.</summary>
    private async Task RunAsync(CancellationToken stoppingToken)
    {
        var failures = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await TryConnectAsync(stoppingToken))
                {
                    var connectedAt = Stopwatch.GetTimestamp();
                    await WaitUntilBrokenAsync(stoppingToken);

                    // Reset the backoff only after a stable connection. Otherwise a broker that
                    // accepts and immediately drops us would be hammered with reconnects.
                    if (Stopwatch.GetElapsedTime(connectedAt) >= _options.MaxReconnectDelay)
                    {
                        failures = 0;
                    }
                }

                var delay = GetReconnectDelay(failures++);
                _logger?.LogInformation("Reconnecting to MQTT broker in {Delay:0.0}s", delay.TotalSeconds);
                await Task.Delay(delay, stoppingToken);
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown.
            }
        }

        await DisconnectAsync();
    }

    private async Task SafeWarnLostOfLogs(string fireInstanceId, double defaultWaitSeconds, int pendingBefore, int pendingAfter)
    {
        try
        {
            if (pendingAfter <= 0) { return; }
            var delta = pendingBefore - pendingAfter;

            var messages = new string[] {
                        "there are many logs in MQTT outgoing queue. some of them will not be saved.",
                        $"for {defaultWaitSeconds:N0} seconds, after job finish to run, the job flushes {delta:N0} log item.",
                        $"{pendingAfter:N0} log messages remains in queue and will not be saved.",
                        $"you can increase the flush default timeout of {defaultWaitSeconds:N0} seconds by settings the LogFlushTimeout property of PlanarJobStartProperties class which you can pass to Start/StartAsync startup method of PlanarJob"
                    };

            foreach (var message in messages)
            {
                var entity = new LogEntity { Message = message, Level = LogLevel.Warning };
                await PublishMessageAsync(fireInstanceId, MessageBrokerChannels.AppendLog, MqttQualityOfServiceLevel.ExactlyOnce, entity);
            }
        }
        catch
        {
            // *** DO NOTHING *** //
        }
    }

    private byte[] SerializeMessage(string fireInstanceId, MessageBrokerChannels channel, object? message)
    {
        var cloudEvent = CreateCloudEvent(fireInstanceId, channel, message);
        var bytes = _formatter.EncodeStructuredModeMessage(cloudEvent, out _);
        return bytes.ToArray();
    }

    private async Task StopAsync(string fireInstanceId)
    {
        var defaultWait = PlanarJobCommon.Properties.LogFlushTimeout;
        var pendingBefore = _publishQueue.Count;
        await WaitUntilEmptyAsync(defaultWait);
        var pendingAfter = _publishQueue.Count;

        await SafeWarnLostOfLogs(fireInstanceId, defaultWait.TotalSeconds, pendingBefore, pendingAfter);

        await DisposeAsync();
    }

    private async Task<bool> TryConnectAsync(CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(_options.ConnectTimeout);

        try
        {
            _connectionId++; // Only this loop writes it.

            var result = await Client.ConnectAsync(_clientOptions, timeout.Token);
            if (result.ResultCode == MqttClientConnectResultCode.Success)
            {
                _logger?.LogInformation("Connected to MQTT broker {Host}:{Port}", _options.Host, _options.Port);
                return true;
            }

            // For example wrong credentials. Keep retrying, since it may be fixed on the broker.
            _logger?.LogError("MQTT broker {Host}:{Port} rejected the connection: {ResultCode} {Reason}",
                _options.Host, _options.Port, result.ResultCode, result.ReasonString);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            _logger?.LogWarning(ex, "Could not connect to MQTT broker {Host}:{Port}", _options.Host, _options.Port);
        }

        return false;
    }

    /// <summary>Returns once the connection dropped, or was closed after a failed health check.</summary>
    private async Task WaitUntilBrokenAsync(CancellationToken stoppingToken)
    {
        // A wake-up may be left over from an earlier connection, so always check the real state.
        while (Client.IsConnected)
        {
            if (_unhealthyConnectionId == _connectionId)
            {
                await DisconnectAsync();
                return;
            }

            await _wakeUp.WaitAsync(stoppingToken);
        }
    }

    private async Task WaitUntilEmptyAsync(TimeSpan span)
    {
        _publishQueue.CompleteAdding();

        try
        {
            // The task ends only after the last message was sent, while an empty queue may still have one in progress.
            await _publishLoop.WaitAsync(span, CancellationToken.None);
        }
        catch
        {
            // DO NOTHING: The queue may still have messages, but the application is shutting down anyway.
        }
    }
}