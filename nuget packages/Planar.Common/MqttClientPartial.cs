using Microsoft.Extensions.Logging;
using System.IO;
using System.Threading.Tasks;

namespace Planar.Common;

internal sealed partial class PlanarMqttClient
{
    private static PlanarMqttClient? _instance;

    public static PlanarMqttClient Instance => _instance ?? throw new InvalidDataException("MqttClient instance is not initialized.");

    public static async Task Initialize(string? host, int port, ILogger? logger)
    {
        var options = new MqttConnectionOptions();
        if (port > 0)
        {
            options.Port = port;
        }

        if (!string.IsNullOrWhiteSpace(host))
        {
            options.Host = host;
        }

        _instance = new PlanarMqttClient(options, logger);
    }

    public static bool IsInitialized => _instance != null;
}