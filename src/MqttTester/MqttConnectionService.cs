using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using System.Diagnostics;

namespace MqttTester;

/// <summary>Starts the MQTT client, then checks its connection on a fixed interval and logs the result.</summary>
public sealed class MqttConnectionService(
    MqttClient mqttClient,
    IOptions<MqttConnectionOptions> options,
    ILogger<MqttConnectionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        mqttClient.Start();

        using var timer = new PeriodicTimer(options.Value.PingInterval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await mqttClient.HealthCheck(stoppingToken);
                    logger.LogDebug("MQTT connection is healthy");
                }
                catch (MqttUnhealthyException ex)
                {
                    // Must not escape: an unhandled exception here would stop the whole host.
                    // MqttClient is already reconnecting, so there is nothing else to do.
                    logger.LogError(ex, "MQTT connection is unhealthy");
                }
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }
}