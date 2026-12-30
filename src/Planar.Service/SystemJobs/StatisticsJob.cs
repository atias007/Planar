using AutoMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Service.Data;
using Planar.Service.General;
using Planar.Service.MapperProfiles;
using Planar.Service.Model;
using Planar.Service.Model.DataObjects;
using Quartz;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.SystemJobs;

public sealed class StatisticsJob(IServiceScopeFactory serviceScope, ILogger<StatisticsJob> logger) :
    SystemJob, IJob
{
    private readonly ILogger<StatisticsJob> _logger = logger;
    private readonly IServiceScopeFactory _serviceScope = serviceScope;

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        await SafeDoWork(context, cancellationToken);
    }

    public static async Task Schedule(ISchedulerFactory schedulerFactory, CancellationToken stoppingToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(stoppingToken);
        const string description = "System job for saving statistics data to database";
        var cronexpr = "0 5 0 ? * *";
        await ScheduleLowPriority<StatisticsJob>(scheduler, description, cronexpr, stoppingToken);
    }

    private async Task SafeDoWork(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        using var scope = _serviceScope.CreateScope();
        try
        {
            var data = scope.ServiceProvider.GetRequiredService<IMetricsData>();
            var rows = await data.SetMaxConcurrentExecution(cancellationToken);
            _logger.LogDebug("statistics job execute {Method} with {Total} effected row(s)", nameof(data.SetMaxConcurrentExecution), rows);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "fail to set max concurrent execution");
        }

        try
        {
            var rows = await FillAnomaly(scope.ServiceProvider, cancellationToken);
            _logger.LogDebug("statistics job execute {Method} with {Total} effected row(s)", nameof(FillAnomaly), rows);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "fail to fill anomaly execution");
        }

        try
        {
            var data = scope.ServiceProvider.GetRequiredService<IMetricsData>();
            var rows = await data.FillJobCounters(cancellationToken);
            _logger.LogDebug("statistics job execute {Method} with {Total} effected row(s)", nameof(IMetricsData.FillJobCounters), rows);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "fail to fill job counter execution");
        }

        try
        {
            var data = scope.ServiceProvider.GetRequiredService<IMetricsData>();
            var rows = await data.BuildJobStatistics();
            _logger.LogDebug("statistics job execute {Method} with {Total} effected row(s)", nameof(data.BuildJobStatistics), rows);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "fail to build job statistics execution");
        }

        SafeSetLastRun(context, _logger);
    }

    private async Task<JobStatistics> SafeSetStatisticsCache(CancellationToken cancellationToken = default)
    {
        var task1 = SafeSetDurationStatisticsCache(cancellationToken);
        var task2 = SafeSetEffectedRowsStatisticsCache(cancellationToken);
        var result = new JobStatistics
        {
            JobDurationStatistics = await task1,
            JobEffectedRowsStatistic = await task2,
        };

        return result;
    }

    private async Task<IEnumerable<JobDurationStatistic>> SafeSetDurationStatisticsCache(CancellationToken cancellationToken = default)
    {
        IEnumerable<JobDurationStatistic> statistics = [];
        try
        {
            using var scope = _serviceScope.CreateScope();
            var data = scope.ServiceProvider.GetRequiredService<IMetricsData>();
            statistics = await data.GetJobDurationStatistics(cancellationToken);
            var cache = scope.ServiceProvider.GetRequiredService<IMemoryCache>();
            cache.Set(nameof(IMetricsData.GetJobDurationStatistics), statistics, StatisticsUtil.DefaultCacheSpan);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "fail to save job duration statistics cache while running system job: {Name}", nameof(StatisticsJob));
        }

        return statistics;
    }

    private async Task<IEnumerable<JobEffectedRowsStatistic>> SafeSetEffectedRowsStatisticsCache(CancellationToken cancellationToken = default)
    {
        IEnumerable<JobEffectedRowsStatistic> statistics = [];

        try
        {
            using var scope = _serviceScope.CreateScope();
            var data = scope.ServiceProvider.GetRequiredService<IMetricsData>();
            statistics = await data.GetJobEffectedRowsStatistics(cancellationToken);
            var cache = scope.ServiceProvider.GetRequiredService<IMemoryCache>();
            cache.Set(nameof(IMetricsData.GetJobEffectedRowsStatistics), statistics, StatisticsUtil.DefaultCacheSpan);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "fail to save job duration statistics cache while running system job: {Name}", nameof(StatisticsJob));
        }

        return statistics;
    }

    private async Task<int> FillAnomaly(IServiceProvider serviceProvider, CancellationToken cancellationToken = default)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var data = scope.ServiceProvider.GetRequiredService<IMetricsData>();
        var logsQuery = data.GetNullAnomaly();
        var config = new MapperConfiguration(cfg => cfg.AddProfile<MetricsProfile>(), LoggerFactory.Create(b => b.AddConsole()));
        var mapper = config.CreateMapper();
        var logs = await mapper.ProjectTo<JobInstanceLogForStatistics>(logsQuery).ToListAsync(cancellationToken);
        var statistics = await SafeSetStatisticsCache(cancellationToken);

        foreach (var item in logs)
        {
            StatisticsUtil.SetAnomaly(item, statistics);
        }

        var notNullLogs = logs.Where(l => l.Anomaly != null).ToList();
        var logsToSave = mapper.Map<IEnumerable<JobInstanceLog>>(notNullLogs)
            .Where(l => l.Anomaly != null);

        data.SetAnomaly(logsToSave);
        await data.SaveChangesAsync(cancellationToken);
        return logs.Count;
    }
}