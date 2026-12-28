using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MqttTester;

var builder = Host.CreateApplicationBuilder(args);

// Debug level shows every successful ping.
builder.Logging.AddFilter("Messaging.Mqtt", LogLevel.Debug);

builder.Services.Configure<MqttConnectionOptions>(builder.Configuration.GetSection("Mqtt"));
builder.Services.AddSingleton<MqttConnectionService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MqttConnectionService>());

using var host = builder.Build();

var mqtt = host.Services.GetRequiredService<MqttConnectionService>();

// Attach handlers before the host starts. ConnectedAsync also runs after every reconnect.
mqtt.Client.ConnectedAsync += _ => mqtt.Client.SubscribeAsync("my/topic");
mqtt.Client.ApplicationMessageReceivedAsync += e =>
{
    Console.WriteLine($"{e.ApplicationMessage.Topic}: {e.ApplicationMessage.ConvertPayloadToString()}");
    return Task.CompletedTask;
};

await host.RunAsync(); // Runs until Ctrl+C, then disconnects cleanly.