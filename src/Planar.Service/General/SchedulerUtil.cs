using CommonJob;
using Microsoft.Extensions.Logging;
using Planar.API.Common.Entities;
using Planar.Common;
using Planar.Common.Exceptions;
using Planar.Service.API.Helpers;
using Planar.Service.Exceptions;
using Planar.Service.Model.DataObjects;
using Quartz;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.General;

public class SchedulerUtil(ISchedulerFactory schedulerFactory, SchedulerHealthCheckUtil schedulerHealthCheckUtil, JobKeyHelper jobKeyHelper)
{
    public ISchedulerFactory SchedulerFactory => schedulerFactory;

    public bool IsHalted { get; private set; }

    internal async Task<string> SchedulerInstanceId(CancellationToken cancellationToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
        return scheduler.SchedulerInstanceId;
    }

    public async Task Start(CancellationToken cancellationToken = default)
    {
        IsHalted = false;
        var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
        await scheduler.Start(cancellationToken);
    }

    public async Task Shutdown(CancellationToken cancellationToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
        await scheduler.Shutdown(true, cancellationToken);
    }

    public async Task Stop(CancellationToken cancellationToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
        await scheduler.Standby(cancellationToken);
        IsHalted = true;
    }

    public async Task<ITrigger?> GetCircuitBreakerTrigger(JobKey jobKey)
    {
        var triggerKey = AutoResumeJobUtil.GetResumeTriggerKey(jobKey);
        var scheduler = await schedulerFactory.GetScheduler();
        var trigger = await scheduler.GetTrigger(triggerKey);
        return trigger;
    }

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Check if the scheduler is not started and running
            if (!await IsSchedulerRunning(cancellationToken)) { return false; }

            // Check if the last run was within a reasonable time frame (e.g., 5 minutes)
            var timeSinceLastRun = DateTimeOffset.UtcNow - schedulerHealthCheckUtil.LastRun;
            if (timeSinceLastRun.TotalMinutes < 5) { return true; }

            // health check job not running for long time & there is enough available threads to run job
            var running = await CountRunningJobs(cancellationToken);
            var maxConcurrency = AppSettings.General.MaxConcurrency;
            if (running < maxConcurrency) { return false; }
            return true;
        }
        catch
        {
            // If any exception occurs, consider the scheduler unhealthy
            return false;
        }
    }

    public async Task HealthCheck(ILogger? logger = null)
    {
        if (!await IsHealthyAsync())
        {
            var scheduler = await schedulerFactory.GetScheduler();
            logger?.LogError("HealthCheck fail. Scheduler status is {Status}", scheduler.Status);

            throw new PlanarException($"scheduler is not running. In {scheduler.Status} status");
        }
    }

    public async Task<bool> IsSchedulerRunning(CancellationToken cancellationToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
        return scheduler.Status == SchedulerStatus.Running;
    }

    public async Task<bool> IsJobRunning(JobKey jobKey, CancellationToken cancellationToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
        var filter = new FireInstanceQuery
        {
            Job = jobKey,
            IncludeTotalCount = true,
            Take = 0
        };

        var allRunning = await scheduler.QueryFireInstances(filter, cancellationToken);
        return allRunning.TotalCount > 0;
    }

    public async Task<bool> IsTriggerRunning(TriggerKey triggerKey, CancellationToken cancellationToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
        var filter = new FireInstanceQuery
        {
            TriggerName = NameMatcher<TriggerKey>.NameEquals(triggerKey.Name),
            TriggerGroup = GroupMatcher<TriggerKey>.GroupEquals(triggerKey.Group),
            IncludeTotalCount = true,
            Take = 0
        };

        var allRunning = await scheduler.QueryFireInstances(filter, cancellationToken);
        return allRunning.TotalCount > 0;
    }

    public async Task<int> CountRunningJobs(CancellationToken cancellationToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
        var filter = new FireInstanceQuery
        {
            Take = PagedQuery.All
        };

        var jobs = await scheduler.QueryFireInstances(filter, cancellationToken);
        var total = jobs.Items
            .Count(j => j.JobKey != null && !JobKeyHelper.IsSystemJobKey(j.JobKey));

        return total;
    }

    public async Task<RunningJobDetails?> GetRunningJob(string instanceId, CancellationToken cancellationToken = default)
    {
        var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
        var jobs = await scheduler.QueryFireInstances(new FireInstanceQuery
        {
            Take = PagedQuery.All,
        }, cancellationToken);

        var context = jobs.Items.FirstOrDefault(j => string.Equals(j.FireInstanceId, instanceId, StringComparison.OrdinalIgnoreCase));
        if (context?.JobKey == null) { return null; }

        var jobDetails = await scheduler.GetJobDetail(context.JobKey, cancellationToken);
        if (jobDetails == null) { return null; }

        var details = new RunningJobDetails();
        MapJobRowDetails(jobDetails, details);
        MapJobFireInstance(context, details);
        return details;
    }

    public async Task<List<RunningJobDetails>> GetRunningJobs(CancellationToken cancellationToken = default)
    {
        var result = new ConcurrentBag<RunningJobDetails>();
        var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
        var jobs = await scheduler.QueryFireInstances(new FireInstanceQuery
        {
            Take = PagedQuery.All,
        }, cancellationToken);

        await Parallel.ForEachAsync(jobs.Items, new ParallelOptions { CancellationToken = cancellationToken }, async (fi, ct) =>
        {
            if (fi.JobKey == null) { return; }
            var jobDetails = await scheduler.GetJobDetail(fi.JobKey, ct);
            if (jobDetails == null) { return; }
            var details = new RunningJobDetails();
            MapJobRowDetails(jobDetails, details);
            MapJobFireInstance(fi, details);
            result.Add(details);
        });

        var response = result.OrderBy(r => r.Name).ToList();
        return response;
    }

    public async Task<bool> StopRunningJob(string instanceId, CancellationToken cancellationToken = default)
    {
        try
        {
            var jobKey = await jobKeyHelper.GetJobKey(instanceId);
            var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
            var resultJob = await scheduler.Interrupt(jobKey, cancellationToken);
            return resultJob;
        }
        catch (RestNotFoundException)
        {
            var scheduler = await schedulerFactory.GetScheduler(cancellationToken);
            var result = await scheduler.InterruptFireInstance(instanceId, cancellationToken);
            return result;
        }
    }

    public static JobBasicDetails MapJobRowDetails(IJobDetail source)
    {
        var result = new JobBasicDetails();
        MapJobRowDetails(source, result);
        return result;
    }

    public static void MapJobRowDetails(IJobDetail source, JobBasicDetails target)
    {
        target.Id = JobKeyHelper.GetJobId(source) ?? string.Empty;
        target.Name = source.Key.Name;
        target.Group = source.Key.Group;
        target.Description = source.Description;
        target.JobType = GetJobTypeName(source);
    }

    public static string GetJobTypeName(IJobDetail source)
    {
        const string system = "SystemJob";
        if (JobKeyHelper.IsSystemJobKey(source.Key))
        {
            return system;
        }

        return GetJobTypeName(source.JobType.Type);
    }

    public static string GetJobTypeName(Type type)
    {
        const string defaultTypeName = "Unknown";
        var jobType = GetJobType(type);
        if (jobType == null) { return defaultTypeName; }

        return jobType.Name;
    }

    private static Type? GetJobType(Type type)
    {
        if (type == null) { return null; }

        var list = new List<Type>();
        Type? localType = type;
        while (localType != null)
        {
            list.Add(localType);
            localType = localType.BaseType;
        }

        var index = list.FindIndex(l => l.Name.StartsWith("Base"));
        if (index <= 0) { index = 0; }
        else { index--; }

        return list[index];
    }

    private static void MapJobFireInstance(FireInstance source, RunningJobDetails target)
    {
        target.FireInstanceId = source.FireInstanceId;
        target.ScheduledFireTime = source.ScheduledFireTimeUtc.HasValue ? source.ScheduledFireTimeUtc.Value.ToLocalTime().DateTime : null;
        target.FireTime = source.FireTimeUtc.ToLocalTime().DateTime;
        target.RunTime = DateTimeOffset.UtcNow.Subtract(source.FireTimeUtc);
        target.TriggerName = source.TriggerKey.Name;
        target.Progress = source.Progress.GetValueOrDefault();
        SafeHandleProgressMessage(source, target);
    }

    private static void SafeHandleProgressMessage(FireInstance fireInstance, RunningJobDetails runningJobDetails)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(fireInstance.ProgressMessage)) { return; }
            var parts = fireInstance.ProgressMessage.Split('|');
            if (parts.Length == 0) { return; }
            if (int.TryParse(parts[0], out var effectedRows))
            {
                runningJobDetails.EffectedRows = effectedRows;
            }

            if (parts.Length > 1 && int.TryParse(parts[1], out var exceptionCount))
            {
                runningJobDetails.ExceptionsCount = exceptionCount;
            }

            if (parts.Length > 2 && char.TryParse(parts[2], out var hasWarning))
            {
                runningJobDetails.HasWarnings = hasWarning == 'Y';
            }
        }
        catch
        {
            // ** Do Nothing ** //
        }
    }
}