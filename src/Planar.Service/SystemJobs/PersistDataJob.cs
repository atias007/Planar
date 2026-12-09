using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Service.Data;
using Planar.Service.General;
using Polly;
using Quartz;
using System;
using System.Threading;
using System.Threading.Tasks;
using TimeSpanConverter;
using DbJobInstanceLog = Planar.Service.Model.JobInstanceLog;

namespace Planar.Service.SystemJobs;

public sealed class PersistDataJob(IServiceScopeFactory scopeFactory, ILogger<PersistDataJob> logger) : SystemJob, IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        await SafeDoWork(context, cancellationToken);
    }

    public static async Task Schedule(ISchedulerFactory schedulerFactory, CancellationToken stoppingToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(stoppingToken);
        const string description = "system job for persist log & exception from running jobs";
        var cronexpr = AppSettings.General.PersistRunningJobsSpan.ToCronExpression();
        await ScheduleHighPriority<PersistDataJob>(scheduler, description, cronexpr, stoppingToken: stoppingToken);
    }

    private async Task SafeDoWork(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            await DoWork(cancellationToken);
            SafeSetLastRun(context, logger);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Fail to persist data: {Message}", ex.Message);
        }
    }

    private async Task DoWork(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var schedulerUtil = scope.ServiceProvider.GetRequiredService<SchedulerUtil>();
        var runningJobs = await schedulerUtil.GetPersistanceRunningJobsInfo(cancellationToken);

        if (AppSettings.Cluster.Clustering)
        {
            var clusterUtil = scope.ServiceProvider.GetRequiredService<ClusterUtil>();
            var clusterRunningJobs = await clusterUtil.GetPersistenceRunningJobsInfo(cancellationToken);
            runningJobs ??= [];

            if (clusterRunningJobs != null)
            {
                runningJobs.AddRange(clusterRunningJobs);
            }
        }

        if (runningJobs.Count == 0) { return; }

        foreach (var context in runningJobs)
        {
            var log = new DbJobInstanceLog
            {
                InstanceId = context.InstanceId ?? Consts.Undefined,
                Log = context.Log,
                Exception = context.Exceptions,
                Duration = context.Duration,
            };

            var dal = scope.ServiceProvider.GetRequiredService<IHistoryData>();
            await Policy.Handle<Exception>()
                    .WaitAndRetryAsync(3, i => TimeSpan.FromSeconds(1 * i))
                    .ExecuteAsync(() => dal?.PersistJobInstanceData(log, cancellationToken));
        }
    }
}