using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Service.API.Helpers;
using Planar.Service.Data;
using Planar.Service.Model;
using Quartz;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.SystemJobs;

public sealed class ClearHistoryJob(IServiceScopeFactory serviceScopeFactory, ILogger<ClearHistoryJob> logger) : SystemJob, IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        await SafeDoWork(context, cancellationToken);
    }

    public static async Task Schedule(ISchedulerFactory schedulerFactory, CancellationToken stoppingToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(stoppingToken);
        const string description = "System job for clearing history records from database";
        var cron_expr = "0 30 0 ? * *";
        await ScheduleLowPriority<ClearHistoryJob>(scheduler, description, cron_expr, stoppingToken);
    }

    private async Task SafeDoWork(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        if (!await CheckIfStatisticsJobRun(cancellationToken))
        {
            logger.LogWarning("could not clear history records, statistics job did not run today");
            return;
        }

        Task<IEnumerable<string>> ids;

        try
        {
            ids = GetExistsJobIds(cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "fail to get exists job ids at {Method}()", $"{nameof(ClearHistoryJob)}.{nameof(SafeDoWork)}");
            return;
        }

        await Task.WhenAll(
            ClearJobInstanceLog(cancellationToken),
            ClearTrace(cancellationToken),
            ClearStatistics(cancellationToken),
            ClearProperties(ids.Result, cancellationToken),
            ClearLast(ids.Result, cancellationToken),
            ClearMonitorCountersByJob(ids.Result, cancellationToken),
            ClearMonitorCountersByMonitor(cancellationToken),
            ClearJobStatistics(ids.Result, cancellationToken)
            );

        SafeSetLastRun(context, logger);
    }

    private async Task ClearJobInstanceLog(CancellationToken cancellationToken)
    {
        await ClearJobWithRetentionDaysLog(cancellationToken);
        await ClearJobLog(cancellationToken);
        ////await ClearHistory(ids.Result);
    }

    private async Task<bool> CheckIfStatisticsJobRun(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            var scheduler = await scope.ServiceProvider.GetRequiredService<ISchedulerFactory>().GetScheduler(cancellationToken);
            var job = await scheduler.GetJobDetail(new JobKey(nameof(StatisticsJob), Consts.PlanarSystemGroup), cancellationToken);
            if (job == null || job.JobDataMap == null)
            {
                return false;
            }

            if (!job.JobDataMap.TryGetValue(LastRunKey, out var lastRun)) { return false; }
            var strLastRun = Convert.ToString(lastRun);
            if (string.IsNullOrWhiteSpace(strLastRun)) { return false; }
            if (!DateTime.TryParse(strLastRun, CultureInfo.CurrentCulture, out var lastRunTime)) { return false; }
            return lastRunTime.Date == DateTime.Now.Date;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "fail to check if statistics job run today. skip clear history");
            return false;
        }
    }

    private async Task ClearStatistics(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            var data = scope.ServiceProvider.GetRequiredService<IMetricsData>();
            var rows = await data.ClearStatisticsTables(AppSettings.Retention.StatisticsRetentionDays, cancellationToken);
            logger.LogDebug("clear statistics tables rows (older then {Days} days) with {Total} effected row(s)", AppSettings.Retention.StatisticsRetentionDays, rows);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "fail to clear statistics tables rows (older then {Days} days)", AppSettings.Retention.StatisticsRetentionDays);
        }
    }

    private async Task ClearJobLog(CancellationToken cancellationToken)
    {
        const int BatchSize = 1_000;
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            var data = scope.ServiceProvider.GetRequiredService<IHistoryData>();
            var rows = 0;
            int count;
            do
            {
                count = await data.ClearJobLogTable(AppSettings.Retention.JobLogRetentionDays, BatchSize, cancellationToken);
                rows += count;
                await Task.Delay(1_000, cancellationToken);
            } while (count == BatchSize);

            logger.LogDebug("clear job log table rows (older then {Days} days) with {Total} effected row(s)", AppSettings.Retention.JobLogRetentionDays, rows);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "fail to clear job log table rows (older then {Days} days)", AppSettings.Retention.JobLogRetentionDays);
        }
    }

    private async Task ClearJobWithRetentionDaysLog(CancellationToken cancellationToken)
    {
        const int BatchSize = 1_000;
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            var scheduler = await scope.ServiceProvider.GetRequiredService<ISchedulerFactory>().GetScheduler(cancellationToken);
            var jobs = await scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup(), cancellationToken);
            var data = scope.ServiceProvider.GetRequiredService<IHistoryData>();

            foreach (var item in jobs)
            {
                var job = await scheduler.GetJobDetail(item, cancellationToken);
                if (job == null) { continue; }
                var days = JobHelper.GetLogRetentionDays(job);
                if (days == null) { continue; }
                var jobId = JobHelper.GetJobId(job);
                if (string.IsNullOrEmpty(jobId)) { continue; }

                int count;
                var rows = 0;
                do
                {
                    count = await data.ClearJobLogTable(jobId, days.Value, BatchSize, cancellationToken);
                    rows += count;
                    await Task.Delay(1_000, cancellationToken);
                } while (count == BatchSize);

                logger.LogDebug("clear job {JobId} log table rows (older then {Days} days) with {Total} effected row(s)", jobId, days, rows);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "fail to clear job log table rows (jobs with retention days)");
        }
    }

    private async Task ClearTrace(CancellationToken cancellationToken)
    {
        const int BatchSize = 5_000;
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            var data = scope.ServiceProvider.GetRequiredService<ITraceData>();
            int count;
            var rows = 0;
            do
            {
                count = await data.ClearTraceTable(AppSettings.Retention.TraceRetentionDays, BatchSize, cancellationToken);
                rows += count;
            } while (count == BatchSize);

            logger.LogDebug("clear trace table rows (older then {Days} days) with {Total} effected row(s)", AppSettings.Retention.TraceRetentionDays, rows);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "fail to clear trace table rows (older then {Days} days)", AppSettings.Retention.TraceRetentionDays);
        }
    }

    private async Task<IEnumerable<string>> GetExistsJobIds(CancellationToken cancellationToken)
    {
        using var scope = serviceScopeFactory.CreateScope();
        var scheduler = await scope.ServiceProvider.GetRequiredService<ISchedulerFactory>().GetScheduler(cancellationToken);
        var existsKeys = await scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup(), cancellationToken);
        var filterKeys = existsKeys.Where(x => x.Group != Consts.PlanarSystemGroup).ToList();
        var jobDetailsTasks = filterKeys.Select(k => scheduler.GetJobDetail(k, cancellationToken).AsTask());
        var jobDetails = await Task.WhenAll(jobDetailsTasks);
        var existsIds = jobDetails
                .Where(d => d != null)
                .Select(d => JobKeyHelper.GetJobId(d) ?? string.Empty)
                .ToList();

        var result = existsIds.Where(i => !string.IsNullOrEmpty(i));
        return result;
    }

    ////private async Task ClearHistory(IEnumerable<string> existsIds)
    ////{
    ////    try
    ////    {
    ////        using var scope = serviceScopeFactory.CreateScope();
    ////        var historyData = scope.ServiceProvider.GetRequiredService<IHistoryData>();
    ////        var historyIds = await historyData.GetHistoryJobIds(cancellationToken);
    ////        var toBeDelete = historyIds.Except(existsIds);
    ////        if (toBeDelete.Any())
    ////        {
    ////            await historyData.ClearJobHistory(toBeDelete, cancellationToken);
    ////        }

    ////        logger.LogDebug("clear history table rows with {Total} effected row(s)", toBeDelete.Count());
    ////    }
    ////    catch (Exception ex)
    ////    {
    ////        logger.LogError(ex, "fail to clear history table rows");
    ////    }
    ////}

    private async Task ClearLast(IEnumerable<string> existsIds, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            var historyData = scope.ServiceProvider.GetRequiredService<IHistoryData>();
            var lastIds = await historyData.GetLastHistoryJobIds(cancellationToken);
            var toBeDelete = lastIds.Except(existsIds);
            if (toBeDelete.Any())
            {
                await historyData.ClearHistoryLastLogs(toBeDelete, cancellationToken);
            }

            logger.LogDebug("clear history last table rows with {Total} effected row(s)", toBeDelete.Count());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "fail to clear history last table rows");
        }
    }

    private async Task ClearProperties(IEnumerable<string> existsIds, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            var jobData = scope.ServiceProvider.GetRequiredService<IJobData>();
            var ids = await jobData.GetJobPropertiesIds(cancellationToken);
            var rows = 0;
            foreach (var id in ids)
            {
                if (!existsIds.Contains(id))
                {
                    await jobData.DeleteJobProperty(id, cancellationToken);
                    logger.LogDebug("delete job property for job id {JobId}", id);
                    rows++;
                }
            }

            logger.LogDebug("clear properties table rows with {Total} effected row(s)", rows);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "fail to clear properties table rows");
        }
    }

    private async Task ClearMonitorCountersByJob(IEnumerable<string> existsIds, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            var data = scope.ServiceProvider.GetRequiredService<IMonitorData>();
            var ids = await data.GetMonitorCounterJobIds(cancellationToken);
            var rows = 0;
            foreach (var id in ids)
            {
                if (!existsIds.Contains(id))
                {
                    await data.DeleteMonitorCounterByJobId(id, cancellationToken);
                    logger.LogDebug("delete monitor counter for job id {JobId}", id);
                    rows++;
                }
            }

            logger.LogDebug("clear monitor counter rows with {Total} effected row(s)", rows);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "fail to clear monitor counter rows");
        }
    }

    private async Task ClearMonitorCountersByMonitor(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            var data = scope.ServiceProvider.GetRequiredService<IMonitorData>();
            var ids = await data.GetMonitorCounterIds(cancellationToken);
            var existsIds = await data.GetMonitorActionIds(cancellationToken);
            var rows = 0;
            foreach (var id in ids)
            {
                if (!existsIds.Contains(id))
                {
                    await data.DeleteMonitorCounterByMonitorId(id, cancellationToken);
                    logger.LogDebug("delete monitor counter for monitor id {MonitorId}", id);
                    rows++;
                }
            }

            logger.LogDebug("clear monitor counter rows with {Total} effected row(s)", rows);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "fail to clear monitor counter rows");
        }
    }

    private async Task ClearJobStatistics(IEnumerable<string> existsIds, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = serviceScopeFactory.CreateScope();
            var data = scope.ServiceProvider.GetRequiredService<IMetricsData>();
            var ids1 = await data.GetJobDurationStatisticsIds(cancellationToken);

            var rows = 0;
            foreach (var id in ids1)
            {
                if (!existsIds.Contains(id))
                {
                    var stat = new JobDurationStatistic { JobId = id };
                    await data.DeleteJobStatistic(stat, cancellationToken);
                    logger.LogDebug("delete job duration statistics for job id {JobId}", id);
                    rows++;
                }
            }

            var ids2 = await data.GetJobEffectedRowsStatisticsIds(cancellationToken);
            foreach (var id in ids2)
            {
                if (!existsIds.Contains(id))
                {
                    var stat = new JobEffectedRowsStatistic { JobId = id };
                    await data.DeleteJobStatistic(stat, cancellationToken);
                    logger.LogDebug("delete job effected rows statistics for job id {JobId}", id);
                    rows++;
                }
            }

            logger.LogDebug("clear statistics rows with {Total} effected row(s)", rows);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "fail to clear statistics rows");
        }
    }
}