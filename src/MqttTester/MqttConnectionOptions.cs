namespace MqttTester;

public sealed class MqttConnectionOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 206;

    /// <summary>
    /// Must be unique per running instance: a broker drops the existing connection
    /// when a second client connects with the same id.
    /// </summary>
    public string ClientId { get; set; } = $"{Environment.MachineName}-{Guid.NewGuid():N}";

    public string? Username { get; set; }
    public string? Password { get; set; }
    public bool UseTls { get; set; }

    /// <summary>How often the connection is actively tested with a ping.</summary>
    public TimeSpan PingInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>How long to wait for the broker's ping response before reconnecting.</summary>
    public TimeSpan PingTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>MQTTnet's own keep-alive. It finds dead connections between our pings.</summary>
    public TimeSpan KeepAlivePeriod { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(15);
    public TimeSpan MinReconnectDelay { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromMinutes(1);
}