using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Service.API.Helpers;
using Planar.Service.General;
using Planar.Service.Listeners.Base;
using Planar.Service.Monitor;
using Quartz;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.Listeners;

internal class SchedulerListener(
    IServiceScopeFactory serviceScopeFactory,
    JobDetailsResolver resolver,
    ILogger<SchedulerListener> logger)
    : BaseListener<SchedulerListener>(serviceScopeFactory, logger), ISchedulerListener
{
    private const string _cacheKey = "{0}_{1}";

    public static string Name => nameof(SchedulerListener);

    ValueTask ISchedulerListener.JobAdded(IScheduler scheduler, IJobDetail jobDetail, CancellationToken cancellationToken)
    {
        var task = Task.Run(async () =>
        {
            if (IsSystemJob(jobDetail)) { return; }
            var id = JobKeyHelper.GetJobId(jobDetail);
            if (IsLocked(nameof(ISchedulerListener.JobAdded), id)) { return; }

            var info = new MonitorSystemInfo
            (
                "Job {{JobGroup}}.{{JobName}} (Id: {{JobId}}) with description {{Description}} was added"
            );

            info.MessagesParameters.Add("JobGroup", jobDetail.Key.Group);
            info.MessagesParameters.Add("JobName", jobDetail.Key.Name);
            info.MessagesParameters.Add("JobId", id);
            info.MessagesParameters.Add("Description", jobDetail.Description);
            info.AddMachineName();

            SafeSystemScan(MonitorEvents.JobAdded, info, null);
        }, cancellationToken);

        return new ValueTask(task);
    }

    ValueTask ISchedulerListener.JobDeleted(IScheduler scheduler, JobKey jobKey, CancellationToken cancellationToken)
    {
        var task = Task.Run(async () =>
        {
            if (IsSystemJobKey(jobKey)) { return; }
            if (IsLocked(nameof(ISchedulerListener.JobDeleted), jobKey.ToString())) { return; }
            var info = GetJobKeyMonitorSystemInfo(jobKey, "deleted");
            SafeSystemScan(MonitorEvents.JobDeleted, info, null);
        }, cancellationToken);

        return new ValueTask(task);
    }

    ValueTask ISchedulerListener.JobInterrupted(IScheduler scheduler, JobKey jobKey, CancellationToken cancellationToken)
    {
        var task = Task.Run(() =>
        {
            if (IsSystemJobKey(jobKey)) { return; }
            if (IsLocked(nameof(ISchedulerListener.JobInterrupted), jobKey.ToString())) { return; }
            var info = GetJobKeyMonitorSystemInfo(jobKey, "canceled");
            SafeSystemScan(MonitorEvents.JobCanceled, info, null);
        }, cancellationToken);

        return new ValueTask(task);
    }

    ValueTask ISchedulerListener.JobPaused(IScheduler scheduler, JobKey jobKey, CancellationToken cancellationToken)
    {
        var task = Task.Run(async () =>
        {
            if (IsSystemJobKey(jobKey)) { return; }
            if (IsLocked(nameof(ISchedulerListener.JobPaused), jobKey.ToString())) { return; }
            var info = GetJobKeyMonitorSystemInfo(jobKey, "paused");
            SafeSystemScan(MonitorEvents.JobPaused, info, null);
        }, cancellationToken);

        return new ValueTask(task);
    }

    ValueTask ISchedulerListener.JobResumed(IScheduler scheduler, JobKey jobKey, CancellationToken cancellationToken)
    {
        var task = Task.Run(async () =>
        {
            if (IsSystemJobKey(jobKey)) { return; }
            if (IsLocked(nameof(ISchedulerListener.JobResumed), jobKey.ToString())) { return; }
            var info = GetJobKeyMonitorSystemInfo(jobKey, "resumed");
            SafeSystemScan(MonitorEvents.JobResumed, info, null);
        }, cancellationToken);

        return new ValueTask(task);
    }

    ValueTask ISchedulerListener.SchedulerError(IScheduler scheduler,
        SchedulerErrorContext errorContext,
        CancellationToken cancellationToken)
    {
        var task = Task.Run(() =>
        {
            if (IsLocked(nameof(ISchedulerListener.SchedulerError), null)) { return; }
            _logger.LogError(errorContext.Exception, "scheduler error with message {Message}", errorContext.Message);
            var info = new MonitorSystemInfo
            (
                "Scheduler has error with message '{{ErrorMessage}}' at {{MachineName}}"
            );

            info.MessagesParameters.Add("ErrorMessage", errorContext.Message);
            info.AddMachineName();
            SafeSystemScan(MonitorEvents.SchedulerError, info, errorContext.Exception);
        }, cancellationToken);

        return new ValueTask(task);
    }

    ValueTask ISchedulerListener.SchedulerInStandbyMode(IScheduler scheduler, CancellationToken cancellationToken)
    {
        // *** DONT USE TASK.RUN ***
        if (IsLocked(nameof(ISchedulerListener.SchedulerInStandbyMode), null)) { return new ValueTask(); }
        var info = GetSimpleMonitorSystemInfo($"Scheduler '{scheduler.SchedulerName}' is in standby mode at {{{{MachineName}}}}");
        SafeSystemScan(MonitorEvents.SchedulerInStandbyMode, info, null);
        return new ValueTask();
    }

    ValueTask ISchedulerListener.SchedulerShuttingDown(IScheduler scheduler, CancellationToken cancellationToken)
    {
        // *** DONT USE TASK.RUN ***
        if (IsLocked(nameof(ISchedulerListener.SchedulerShuttingDown), null)) { return new ValueTask(); }
        var info = GetSimpleMonitorSystemInfo($"Scheduler '{scheduler.SchedulerName}' shutting down at {{{{MachineName}}}}");
        SafeSystemScan(MonitorEvents.SchedulerShutdown, info, null);
        return ValueTask.CompletedTask;
    }

    ValueTask ISchedulerListener.SchedulerStarted(IScheduler scheduler, CancellationToken cancellationToken)
    {
        var task = Task.Run(async () =>
        {
            if (IsLocked(nameof(ISchedulerListener.SchedulerStarted), null)) { return; }
            _ = resolver.FillCache();

            _logger.LogInformation("scheduler started");
            var info = GetSimpleMonitorSystemInfo($"Scheduler '{scheduler.SchedulerName}' was started at {{{{MachineName}}}}");
            SafeSystemScan(MonitorEvents.SchedulerStarted, info, null);
        }, cancellationToken);

        return new ValueTask(task);
    }

    ValueTask ISchedulerListener.TriggerPaused(IScheduler scheduler, TriggerKey triggerKey, CancellationToken cancellationToken)
    {
        var task = Task.Run(async () =>
        {
            if (TriggerKeyHelper.IsSystemTriggerKey(triggerKey)) { return; }
            if (IsLocked(nameof(ISchedulerListener.TriggerPaused), triggerKey.ToString())) { return; }
            var info = GetTriggerKeyMonitorSystemInfo(triggerKey, "paused");
            SafeSystemScan(MonitorEvents.TriggerPaused, info, null);
        }, cancellationToken);

        return new ValueTask(task);
    }

    ValueTask ISchedulerListener.TriggerResumed(IScheduler scheduler, TriggerKey triggerKey, CancellationToken cancellationToken)
    {
        var task = Task.Run(async () =>
        {
            if (TriggerKeyHelper.IsSystemTriggerKey(triggerKey)) { return; }
            if (IsLocked(nameof(ISchedulerListener.TriggerResumed), triggerKey.ToString())) { return; }
            var info = GetTriggerKeyMonitorSystemInfo(triggerKey, "resumed");
            SafeSystemScan(MonitorEvents.TriggerResumed, info, null);
        }, cancellationToken);

        return new ValueTask(task);
    }

    private static MonitorSystemInfo GetJobKeyMonitorSystemInfo(JobKey jobKey, string title)
    {
        var info = new MonitorSystemInfo
        (
            $"Job {{{{JobGroup}}}}.{{{{JobName}}}} was {title}"
        );

        info.MessagesParameters.Add("JobGroup", jobKey.Group);
        info.MessagesParameters.Add("JobName", jobKey.Name);
        info.AddMachineName();
        return info;
    }

    private static MonitorSystemInfo GetSimpleMonitorSystemInfo(string messageTemplate)
    {
        var info = new MonitorSystemInfo(messageTemplate);
        info.AddMachineName();
        return info;
    }

    private static MonitorSystemInfo GetTriggerKeyMonitorSystemInfo(TriggerKey triggerKey, string title)
    {
        var info = new MonitorSystemInfo
        (
            $"Trigger {{{{TriggerGroup}}}}.{{{{TriggerName}}}} was {title}"
        );

        info.MessagesParameters.Add("TriggerGroup", triggerKey.Group);
        info.MessagesParameters.Add("TriggerName", triggerKey.Name);
        info.AddMachineName();
        return info;
    }

    private static bool IsLocked(string operation, string? key)
    {
        var cacheKey = GetCacheKey(operation, key ?? string.Empty);
        return !LockUtil.TryLock(cacheKey, TimeSpan.FromSeconds(5));
    }

    private static string GetCacheKey(string operation, string key)
    {
        return string.Format(_cacheKey, operation, key);
    }
}