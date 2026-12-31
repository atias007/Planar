using CloudNative.CloudEvents;
using CloudNative.CloudEvents.NewtonsoftJson;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MQTTnet.Server;
using Planar.Common.PeriodicalBatch;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Planar;

/// <summary>
/// Remembers the ids of recent messages. An id is forgotten when it is older than
/// <paramref name="retention"/> or when more than <paramref name="capacity"/> newer ids were added,
/// whichever comes first. Safe to call from any thread.
/// </summary>
internal sealed class MessageIdempotencyStore(int capacity, TimeSpan retention)
{
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private readonly Queue<(string Id, long Timestamp)> _queue = new(); // oldest first
    private readonly long _retentionMilliseconds = (long)retention.TotalMilliseconds;

    /// <summary>Returns false when the id was already added and is still remembered.</summary>
    /// <param name="id">The unique id of the message.</param>
    /// <param name="timestamp">Current monotonic time in milliseconds (<see cref="Environment.TickCount64"/>).</param>
    public bool TryAdd(string id, long timestamp)
    {
        lock (_lock)
        {
            while (_queue.TryPeek(out var oldest) && timestamp - oldest.Timestamp >= _retentionMilliseconds)
            {
                RemoveOldest();
            }

            if (!_ids.Add(id)) { return false; }

            _queue.Enqueue((id, timestamp));
            if (_queue.Count > capacity) { RemoveOldest(); }

            return true;
        }
    }

    private void RemoveOldest()
    {
        _ids.Remove(_queue.Dequeue().Id);
    }
}

public sealed class MqttBrokerService(ILogger<MqttBrokerService> logger, PeriodicalBatchProducer<AgentInfo> producer) : IHostedService
{
    private sealed record PublishWrapper(Action<CloudEventArgs> Handler, DateTimeOffset CreatedAt);

    private const int _idempotencyCapacity = 200_000;
    private const int _port = 206;
    private static readonly JsonEventFormatter _formatter = new();
    private static readonly MessageIdempotencyStore _idempotencyStore = new(_idempotencyCapacity, TimeSpan.FromMinutes(5));
    private MqttServer _mqttServer = null!;

    private static readonly ConcurrentDictionary<string, PublishWrapper> _events = [];

    public static void RegisterInterceptingPublish(Action<CloudEventArgs> handler, string fireInstanceId)
    {
        var wrapper = new PublishWrapper(handler, DateTimeOffset.UtcNow);
        _events.TryAdd(fireInstanceId, wrapper);
    }

    public static void UnRegisterInterceptingPublish(string fireInstanceId)
    {
        try
        {
            _events.TryRemove(fireInstanceId, out _);
        }
        catch
        {
            // *** DO NOTHING ***
        }
    }

    public static void OnInterceptingPublishAsync(CloudEvent cloudEvent)
    {
        var args = new CloudEventArgs(cloudEvent, cloudEvent.Subject ?? string.Empty);
        Publish(args);
    }

    private static void OnInterceptingPublishAsync(CloudEvent cloudEvent, InterceptingPublishEventArgs arg)
    {
        var args = new CloudEventArgs(cloudEvent, arg.ApplicationMessage.Topic);
        Publish(args);
    }

    private static bool IsDuplicate(CloudEvent cloudEvent)
    {
        var id = cloudEvent.Id;

        // Jobs built with older Planar packages send the channel number (1-2 digits) as id. It is not unique, so it can't be checked.
        if (id is null || id.Length <= 2) { return false; }

        return !_idempotencyStore.TryAdd(id, Environment.TickCount64);
    }

    private static void Publish(CloudEventArgs args)
    {
        // Keep this check first: a message without a handler was not processed, so a retry of it is not a duplicate.
        if (!_events.TryGetValue(args.ClientId, out var handler)) { return; }
        if (IsDuplicate(args.CloudEvent)) { return; }

        try
        {
            handler.Handler.Invoke(args);
        }
        catch (Exception ex)
        {
            Console.Out.WriteLineAsync(ex.ToString());
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var options = new MqttServerOptionsBuilder()
                    .WithDefaultEndpoint()
                    .WithDefaultEndpointPort(_port)
                    .WithDefaultCommunicationTimeout(TimeSpan.FromSeconds(5))
                    .WithKeepAlive()
                    .WithPersistentSessions()
                    .WithTcpKeepAliveInterval(3)
                    .WithTcpKeepAliveRetryCount(3)
                    .Build();

            _mqttServer = new MqttServerFactory().CreateMqttServer(options);
            _mqttServer.ClientConnectedAsync += ClientConnected;
            _mqttServer.InterceptingPublishAsync += InterceptingPublish;
            _mqttServer.StartedAsync += StartedAsync;
            _mqttServer.StoppedAsync += StoppedAsync;
            await _mqttServer.StartAsync();
            logger.LogInformation("Initialize: {Operation}", "Starting MQTT Broker Service...");
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "Initialize: Fail To {Operation}", "Start MQTT Broker Service");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_mqttServer == null) { return; }
        SafeHandle(() => _mqttServer.ClientConnectedAsync -= ClientConnected);
        SafeHandle(() => _mqttServer.InterceptingPublishAsync -= InterceptingPublish);
        SafeHandle(() => _mqttServer.StartedAsync -= StartedAsync);
        await SafeHandleAsync(_mqttServer.StopAsync);
        SafeHandle(_mqttServer.Dispose);
    }

    private static void SafeHandle(Action action)
    {
        try
        {
            action.Invoke();
        }
        catch
        {
            // *** DO NOTHING ***
        }
    }

    private static async Task SafeHandleAsync(Func<Task> func)
    {
        try
        {
            await func.Invoke();
        }
        catch
        {
            // *** DO NOTHING ***
        }
    }

    private async Task ClientConnected(ClientConnectedEventArgs arg)
    {
        SafeHandle(() =>
        logger.LogDebug("New MQTT connection: ClientId = {ClientId}, Endpoint = {RemoteEndPoint}", arg.ClientId, arg.RemoteEndPoint.ToString()));
        if (arg.RemoteEndPoint is not IPEndPoint endpoint) { return; }
        var info = new AgentInfo { ClientId = arg.ClientId, IpAddress = endpoint.Address.ToString(), LastSeen = DateTime.Now };
        await producer.PublishAsync(info);
    }

    private async Task InterceptingPublish(InterceptingPublishEventArgs arg)
    {
        try
        {
            var cloudEvent = arg.ApplicationMessage.ToCloudEvent(_formatter);
            //// **** IMPORTANT: keep await to Task.Run to preserve the log order ***** ////
#pragma warning disable S8949 // The overload accepting a 'CancellationToken' should be used
            await Task.Run(() => OnInterceptingPublishAsync(cloudEvent, arg));
#pragma warning restore S8949 // The overload accepting a 'CancellationToken' should be used
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "fail to handle MQTT published message");
        }

        try
        {
            var info = new AgentInfo { ClientId = arg.ClientId, IpAddress = string.Empty, LastSeen = DateTime.Now };
            _ = producer.PublishAsync(info);
        }
        catch
        {
            // *** DO NOTHING ***
        }
    }

    private async Task StartedAsync(EventArgs arg)
    {
        logger.LogInformation("Initialize: {Operation}", "MQTT Broker Service started");
        await Task.CompletedTask;
    }

    private async Task StoppedAsync(EventArgs arg)
    {
        logger.LogWarning("stopped MQTT Broker Service");
        await Task.CompletedTask;
    }
}