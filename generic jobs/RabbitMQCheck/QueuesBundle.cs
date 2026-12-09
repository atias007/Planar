using Microsoft.Extensions.Configuration;

namespace RabbitMQCheck;

internal class QueuesBundle(IConfigurationSection section, Defaults defaults) : Queue(section, defaults)
{
    public IEnumerable<string> Queues { get; set; } = section.GetSection("queues").Get<string[]>() ?? [];
}