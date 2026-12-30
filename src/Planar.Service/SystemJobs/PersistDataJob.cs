using Quartz;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.SystemJobs;

public sealed class PersistDataJob : SystemJob, IJob
{
    public static async Task Schedule(ISchedulerFactory schedulerFactory, CancellationToken stoppingToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(stoppingToken);
        var name = typeof(PersistDataJob).Name;
        var jobKey = new JobKey(name, Consts.PlanarSystemGroup);
        await scheduler.DeleteJob(jobKey, stoppingToken);
    }

    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        return ValueTask.CompletedTask;
    }
}