using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Service.API;
using Quartz;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.SystemJobs;

internal class ConfigReloadJob(IServiceScopeFactory scopeFactory, ILogger<ConfigReloadJob> logger) : SystemJob, IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        await SafeDoWork(context, cancellationToken);
    }

    public static async Task Schedule(ISchedulerFactory schedulerFactory, CancellationToken stoppingToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(stoppingToken);
        const string description = "system job for reload all config with source url";
        await ScheduleLowPriority<ConfigReloadJob>(scheduler, description, "0 0/20 * * * ?", stoppingToken: stoppingToken);
    }

    private async Task SafeDoWork(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await DoWork(cancellationToken);
            SafeSetLastRun(context, logger);
        }
        catch
        {
            // *** DO NOTHING *** //
        }
    }

    private async Task DoWork(CancellationToken cancellationToken = default)
    {
        using var scope = scopeFactory.CreateScope();
        var configDomain = scope.ServiceProvider.GetRequiredService<ConfigDomain>();
        await configDomain.FlushWithReloadExternalSourceUrl(cancellationToken);
    }
}