namespace MqttTester;

/// <summary>Thrown by <see cref="MqttClient.HealthCheck"/> when there is no healthy connection.</summary>
public sealed class MqttUnhealthyException(string message, Exception? innerException = null)
    : Exception(message, innerException);