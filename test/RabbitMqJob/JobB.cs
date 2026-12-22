using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Job;
using Planar.Job.Attributes;

namespace RabbitMQJob;

[JobRoutingKey("job-b")]
internal class JobB : BaseJob
{
    public override void Configure(IConfigurationBuilder configurationBuilder, IJobExecutionContext context)
    {
    }

    public override async ValueTask ExecuteJob(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < 50; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                Logger.LogCritical("Cancel!!!!");
                break;
            }
            Logger.LogInformation("N: {I}", i);
            await Task.Delay(500, cancellationToken);
        }
    }

    public override void RegisterServices(IConfiguration configuration, IServiceCollection services, IJobExecutionContext context)
    {
        services.AddScoped<DataLayer>();
    }
}