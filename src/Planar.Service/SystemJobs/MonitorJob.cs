using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Service.Data;
using Quartz;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.SystemJobs;

internal class MonitorJob(IServiceScopeFactory scopeFactory, ILogger<MonitorJob> logger) : SystemJob, IJob
{
    private readonly ILogger<MonitorJob> _logger = logger;
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private static readonly int _periodMinutes = Convert.ToInt32(AppSettings.Monitor.MaxAlertsPeriod.TotalMinutes);

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        bool success = true;
        try
        {
            await ResetMonitorCounter(cancellationToken);
        }
        catch (Exception ex)
        {
            success = false;
            _logger.LogError(ex, "fail to reset monitor counter: {Message}", ex.Message);
        }

        try
        {
            await DeleteOldMonitorMutes(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "fail to delete old monitor mutes: {Message}", ex.Message);
        }

        if (success)
        {
            SafeSetLastRun(context, _logger);
        }
    }

    public static async Task Schedule(ISchedulerFactory schedulerFactory, CancellationToken stoppingToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(stoppingToken);
        const string description = "system job for reset monitors with mute status";
        var cronexp = "0 0,15,30,45 * ? * *";
        await ScheduleHighPriority<MonitorJob>(scheduler, description, cronexp, stoppingToken: stoppingToken);
    }

    private async Task ResetMonitorCounter(CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var dal = scope.ServiceProvider.GetRequiredService<IMonitorData>();
        await dal.ResetMonitorCounter(_periodMinutes, cancellationToken);
    }

    private async Task DeleteOldMonitorMutes(CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var dal = scope.ServiceProvider.GetRequiredService<IMonitorData>();
        await dal.DeleteOldMonitorMutes(cancellationToken);
    }
}