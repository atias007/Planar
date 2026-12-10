using Planar.API.Common.Entities;
using Planar.Common;
using Planar.Common.Exceptions;
using Planar.Common.Helpers;
using Planar.Service.API.Helpers;
using Planar.Service.Data;
using Planar.Service.Exceptions;
using Planar.Service.General;
using Planar.Service.MapperProfiles;
using Planar.Service.Model;
using Quartz;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using static Planar.Service.API.JobDomain;

namespace Planar.Service.API;

public class TriggerDomain(IServiceProvider serviceProvider) : BaseJobBL<TriggerDomain, IJobData>(serviceProvider)
{
    #region Data

    public async Task ClearData(string id)
    {
        var info = await GetTriggerDetailsForDataCommands(id);
        if (info.Trigger == null || info.JobDetails == null) { return; }

        var validKeys = info.Trigger.JobDataMap.Keys.Where(Consts.IsDataKeyValid);
        var keyCount = validKeys.Count();
        foreach (var key in validKeys)
        {
            info.JobDetails.JobDataMap.Remove(key);
        }

        var pausedTriggers = await GetPausedTriggers(info.JobKey);
        var scheduler = await GetScheduler();
        await scheduler.PauseJob(info.JobKey);

        try
        {
            var triggers = await BuildTriggers(info.Trigger);
            await scheduler.ScheduleJob(info.JobDetails, triggers, ScheduleJobOptions.Replacing);
            AuditTriggerSafe(info.TriggerKey, $"clear trigger data. {keyCount} key(s)");
        }
        finally
        {
            await PauseTriggers(info.JobKey, pausedTriggers);
        }
    }

    internal static ApplyDataInfo? ApplyDataInner(ITrigger trigger, KeyValuePair<string, string?> data)
    {
        var new_value = (data.Value ?? string.Empty).Trim();
        if (trigger.JobDataMap.TryGetValue(data.Key, out object? value))
        {
            var current_value = PlanarConvert.ToString(value) ?? string.Empty;
            if (current_value == new_value) { return null; }

            trigger.JobDataMap[data.Key] = new_value;
            return new ApplyDataInfo
            {
                TriggerKey = trigger.Key,
                Description = GetTriggerAuditDescription("update", data.Key),
                AdditionalInfo = new { value = new_value }
            };
        }
        else
        {
            var dataCount = CountUserJobDataItems(trigger.JobDataMap);
            if (dataCount >= Consts.MaximumJobDataItems)
            {
                throw new RestValidationException("trigger data", $"trigger data items exceeded maximum limit of {Consts.MaximumJobDataItems}");
            }

            trigger.JobDataMap[data.Key] = new_value;
            return new ApplyDataInfo
            {
                TriggerKey = trigger.Key,
                Description = GetTriggerAuditDescription("add", data.Key),
                AdditionalInfo = new { value = new_value }
            };
        }
    }

    public async Task PutData(JobOrTriggerDataRequest request, PutMode mode, bool skipSystemCheck = false)
    {
        var info = await GetTriggerDetailsForDataCommands(request.Id, request.DataKey, skipSystemCheck);
        ValidateMaxLength(request.DataValue, 1000, "value", string.Empty);
        if (info.Trigger == null || info.JobDetails == null) { return; }

        var new_value = (request.DataValue ?? string.Empty).Trim();
        string description;

        if (info.Trigger.JobDataMap.TryGetValue(request.DataKey, out object? value))
        {
            if (mode == PutMode.Add)
            {
                throw new RestConflictException($"data with key '{request.DataKey}' already exists");
            }

            var current_value = PlanarConvert.ToString(value) ?? string.Empty;
            if (current_value == new_value) { return; }

            info.Trigger.JobDataMap[request.DataKey] = new_value;
            description = GetTriggerAuditDescription("update", request.DataKey);
        }
        else
        {
            if (mode == PutMode.Update)
            {
                throw new RestNotFoundException($"data with key '{request.DataKey}' not found");
            }

            var dataCount = CountUserJobDataItems(info.Trigger.JobDataMap);
            if (dataCount >= Consts.MaximumJobDataItems)
            {
                throw new RestValidationException("trigger data", $"trigger data items exceeded maximum limit of {Consts.MaximumJobDataItems}");
            }

            info.Trigger.JobDataMap[request.DataKey] = new_value;
            description = GetTriggerAuditDescription("add", request.DataKey);
        }

        var pausedTriggers = await GetPausedTriggers(info.JobKey);
        var scheduler = await GetScheduler();
        await scheduler.PauseJob(info.JobKey);

        try
        {
            var triggers = await BuildTriggers(info.Trigger);
            await scheduler.ScheduleJob(info.JobDetails, triggers, ScheduleJobOptions.Replacing);
            AuditTriggerSafe(info.TriggerKey, description, new { value = new_value });
        }
        finally
        {
            await PauseTriggers(info.JobKey, pausedTriggers);
        }
    }

    public async Task RemoveData(string id, string key)
    {
        var info = await GetTriggerDetailsForDataCommands(id, key);
        if (info.Trigger == null || info.JobDetails == null) { return; }

        ValidateDataKeyExists(info.Trigger, key, id);

        info.Trigger.JobDataMap.TryGetValue(key, out object? value);
        var auditValue = PlanarConvert.ToString(value);
        info.Trigger.JobDataMap.Remove(key);

        var pausedTriggers = await GetPausedTriggers(info.JobKey);
        var scheduler = await GetScheduler();
        await scheduler.PauseJob(info.JobKey);

        try
        {
            var triggers = await BuildTriggers(info.Trigger);
            await scheduler.ScheduleJob(info.JobDetails, triggers, ScheduleJobOptions.Replacing);
            AuditTriggerSafe(info.TriggerKey, GetTriggerAuditDescription("remove", key), new { value = auditValue?.Trim() }, addTriggerInfo: true);
        }
        finally
        {
            await PauseTriggers(info.JobKey, pausedTriggers);
        }
    }

    private static string GetTriggerAuditDescription(string operation, string key)
    {
        return $"{operation} trigger data with key '{key}' ({{{{TriggerId}}}})";
    }

    private static bool IsDataKeyExists(ITrigger trigger, string key)
    {
        if (trigger == null) { return false; }
        var result = trigger.JobDataMap.Any(k => string.Equals(key, k.Key, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    private static void ValidateDataKeyExists(ITrigger trigger, string key, string triggerId)
    {
        if (!IsDataKeyExists(trigger, key))
        {
            throw new RestValidationException($"{key}", $"data with Key '{key}' could not found in trigger '{triggerId}' (name '{trigger?.Key.Name}')");
        }
    }

    private async Task<List<ITrigger>> BuildTriggers(ITrigger trigger)
    {
        var scheduler = await GetScheduler();
        var triggers = (await scheduler.GetTriggersOfJob(trigger.JobKey)).ToList();
        triggers.RemoveAll(t => TriggerHelper.Equals(t.Key, trigger.Key));
        triggers.Add(trigger);
        return triggers;
    }

    private async Task<DataCommandDto> GetTriggerDetailsForDataCommands(string triggerId, string? key = null, bool skipSystemCheck = false)
    {
        var result = new DataCommandDto();

        // Get Trigger
        var trigger = await GetTriggerById(triggerId);
        result.TriggerKey = trigger.Key;
        result.Trigger = trigger;

        // Get Job
        result.JobKey = result.Trigger.JobKey;
        var scheduler = await GetScheduler();
        result.JobDetails = await scheduler.GetJobDetail(result.JobKey);
        if (result.JobDetails == null) { return result; }

        // Validation
        if (key != null)
        {
            ValidateSystemDataKey(key);
        }

        if (!skipSystemCheck)
        {
            ValidateSystemTrigger(trigger);
            ValidateSystemJob(result.JobKey);
        }

        await ValidateTriggerNotRunning(trigger.Key);

        return result;
    }

    #endregion Data

    public static string GetCronDescription(string expression)
    {
        try
        {
            return TriggerDetailsProfile.GetCronDescription(expression);
        }
        catch (FormatException ex)
        {
            const string errorString = "Error: ";
            const string doubleSpace = "  ";
            const string singleSpace = " ";
            var error = ex.Message?
                .Replace(errorString, string.Empty)
                .Replace(doubleSpace, singleSpace)
                .ToLowerInvariant();

            throw new RestValidationException(nameof(expression), error ?? "general error");
        }
    }

    public async Task Delete(string triggerId)
    {
        var trigger = await GetTriggerById(triggerId);
        ValidateSystemTrigger(trigger);
        var scheduler = await GetScheduler();
        await scheduler.PauseTrigger(trigger.Key);
        var details = await GetTriggerDetails(trigger);
        var success = await scheduler.UnscheduleJob(trigger.Key);
        if (!success)
        {
            throw new PlanarException($"fail to remove trigger {triggerId}");
        }

        // audit
        object? obj = details.SimpleTriggers.Count != 0 ? details.SimpleTriggers[0] : details.CronTriggers.FirstOrDefault();
        AuditJobSafe(trigger.JobKey, $"trigger '{trigger.Key.Name}' removed", obj);
    }

    public async Task<TriggerRowDetails> Get(string triggerId)
    {
        var trigger = await GetTriggerById(triggerId);
        var result = await GetTriggerDetails(trigger);
        return result;
    }

    public async Task<TriggerRowDetails> GetByJob(string id)
    {
        var jobKey = await JobKeyHelper.GetJobKey(id);
        var result = await GetTriggersDetails(jobKey);
        return result;
    }

    public async Task<IEnumerable<string>> GetAllIds()
    {
        var scheduler = await GetScheduler();
        var keys = await scheduler.GetTriggerKeys(GroupMatcher<TriggerKey>.AnyGroup());
        var tasks = keys.Select(k => scheduler.GetTrigger(k).AsTask()).ToList();
        var triggers = await Task.WhenAll(tasks);
        var triggersIds = triggers
            .Where(t => t != null)
            .Select(t => TriggerHelper.GetTriggerId(t) ?? string.Empty)
            .Where(id => !string.IsNullOrWhiteSpace(id));
        return triggersIds;
    }

    public async Task<IEnumerable<PausedTriggerDetails>> GetPausedTriggers()
    {
        var scheduler = await GetScheduler();
        var triggers = await scheduler.GetTriggerKeys(GroupMatcher<TriggerKey>.AnyGroup());
        var states = await Task.WhenAll(triggers.Select(async key => (Key: key, State: await scheduler.GetTriggerState(key))));
        var pausedKeys = states.Where(x => x.State == TriggerState.Paused).Select(x => x.Key).ToList();

        var tasks = new List<Task<ITrigger?>>();
        foreach (var k in pausedKeys)
        {
            if (TriggerHelper.IsSystemTriggerKey(k)) { continue; }
            tasks.Add(scheduler.GetTrigger(k).AsTask());
        }

        await Task.WhenAll(tasks);
        var pausedTriggers = tasks.Select(t => t.Result);
        var result = Mapper.Map<List<PausedTriggerDetails>>(pausedTriggers);
        return result;
    }

    public async Task Pause(JobOrTriggerKey request)
    {
        var trigger = await GetTriggerById(request.Id);
        var scheduler = await GetScheduler();
        await scheduler.PauseTrigger(trigger.Key);

        // audit
        AuditJobSafe(trigger.JobKey, $"trigger '{trigger.Key.Name}' paused");
    }

    public async Task Resume(JobOrTriggerKey request)
    {
        var trigger = await GetTriggerById(request.Id);
        var scheduler = await GetScheduler();
        await scheduler.ResumeTrigger(trigger.Key);

        // audit
        AuditJobSafe(trigger.JobKey, $"trigger '{trigger.Key.Name}' resume");

        // cancel auto resume when trigger is resumed and job is fully active
        var resume = await AutoResumeJobUtil.GetAutoResumeDate(scheduler, trigger.JobKey);
        if (resume == null) { return; }
        var mode = await JobHelper.GetJobActiveMode(scheduler, trigger.JobKey);
        if (mode == JobActiveMembers.Active)
        {
            await CancelQueuedResumeJob(trigger.JobKey);
        }
    }

    public async Task UpdateCron(UpdateCronRequest request)
    {
        var trigger = await GetTriggerById(request.Id);
        ValidateSystemTrigger(trigger);
        var cronTrigger = ValidateCronTrigger(trigger, request);
        if (cronTrigger.CronExpressionString == request.CronExpression) { return; }

        var sourceCron = cronTrigger.CronExpressionString;
        var replacement = cronTrigger.GetTriggerBuilder()
            .WithCronSchedule(request.CronExpression, x => x
                .InTimeZone(cronTrigger.TimeZone)
                .WithMisfireInstruction(cronTrigger.MisfireInstruction))
            .Build();

        try
        {
            var scheduler = await GetScheduler();
            await scheduler.RescheduleJob(trigger.Key, replacement);
        }
        catch (Exception ex)
        {
            ValidateTriggerNeverFire(ex, request.Id);
            throw;
        }

        // audit
        var obj = new { from = sourceCron, to = request.CronExpression };
        AuditJobSafe(trigger.JobKey, $"update trigger '{trigger.Key.Name}' cron expression", obj);
    }

    public async Task UpdateInterval(UpdateIntervalRequest request)
    {
        var trigger = await GetTriggerById(request.Id);
        ValidateSystemTrigger(trigger);
        var simpleTrigger = ValidateSimpleTrigger(trigger, request);
        ValidateIntervalForTrigger(simpleTrigger, request.Interval);
        if (simpleTrigger.RepeatInterval == request.Interval) { return; }

        var sourceInterval = simpleTrigger.RepeatInterval;
        var replacement = simpleTrigger.GetTriggerBuilder()
            .WithSimpleSchedule(x => x
                .WithInterval(request.Interval)
                .WithMisfireInstruction(simpleTrigger.MisfireInstruction)
                .WithRepeatCount(simpleTrigger.RepeatCount))
            .Build();

        try
        {
            var scheduler = await GetScheduler();
            await scheduler.RescheduleJob(trigger.Key, replacement);
        }
        catch (Exception ex)
        {
            ValidateTriggerNeverFire(ex, request.Id);
            throw;
        }

        // audit
        var obj = new { from = FormatTimeSpan(sourceInterval), to = FormatTimeSpan(request.Interval) };
        AuditJobSafe(trigger.JobKey, $"update trigger '{trigger.Key.Name}' interval", obj);
    }

    public async Task UpdateTimeout(UpdateTimeoutRequest request)
    {
        // Get Trigger & Job
        var trigger = await GetTriggerById(request.Id);
        var scheduler = await GetScheduler();
        var jobDetails = await scheduler.GetJobDetail(trigger.JobKey);

        // Validations
        if (jobDetails == null) { return; }
        ValidateSystemTrigger(trigger);
        await ValidateJobNotRunning(trigger.JobKey);

        var timeout = TriggerHelper.GetTimeout(trigger);
        if (timeout == request.Timeout) { return; }
        TriggerHelper.SetTimeout(trigger, request.Timeout);

        var pausedTriggers = await GetPausedTriggers(jobDetails.Key);
        await scheduler.PauseJob(jobDetails.Key);

        try
        {
            var triggers = await BuildTriggers(trigger);
            await scheduler.ScheduleJob(jobDetails, triggers, ScheduleJobOptions.Replacing);
        }
        finally
        {
            await PauseTriggers(jobDetails.Key, pausedTriggers);
        }

        // audit
        var obj = new { from = FormatTimeSpan(timeout), to = FormatTimeSpan(request.Timeout) };
        AuditJobSafe(trigger.JobKey, $"update trigger '{trigger.Key.Name}' timeout", obj);
    }

    private static string FormatTimeSpan(TimeSpan? value)
    {
        if (value == null) { return string.Empty; }
        return $"{value:\\(d\\)\\ hh\\:mm\\:ss}";
    }

    private static string? GetTriggerId(ITrigger? trigger)
    {
        if (trigger == null)
        {
            throw new PlanarJobException("trigger is null at TriggerHelper.GetTriggerId(ITrigger)");
        }

        return TriggerHelper.GetTriggerId(trigger);
    }

    private static ICronTrigger ValidateCronTrigger(ITrigger trigger, UpdateCronRequest request)
    {
        if (trigger is not ICronTrigger cronTrigger)
        {
            throw new RestValidationException("triggerId", $"trigger '{request.Id}' is not cron trigger");
        }

        return cronTrigger;
    }

    private static void ValidateIntervalForTrigger(ISimpleTrigger trigger, TimeSpan interval)
    {
        if (trigger.RepeatCount >= 0 && interval.TotalSeconds < 60)
        {
            throw new RestValidationException("interval", $"interval has invalid value. interval must be greater or equals to 1 minute");
        }
    }

    private static ISimpleTrigger ValidateSimpleTrigger(ITrigger trigger, UpdateIntervalRequest request)
    {
        if (trigger is not ISimpleTrigger simpleTrigger)
        {
            throw new RestValidationException("triggerId", $"trigger '{request.Id}' is not simple trigger");
        }

        return simpleTrigger;
    }

    private static void ValidateSystemTrigger(ITrigger trigger)
    {
        if (TriggerHelper.IsSystemTriggerKey(trigger.Key))
        {
            throw new RestValidationException("triggerId", "forbidden: this is system trigger and it should not be modified or deleted");
        }

        ValidateSystemJob(trigger.JobKey);
    }

    private async Task<bool> CancelQueuedResumeJob(JobKey jobKey)
    {
        var scheduler = await GetScheduler();
        var cancelAutoResume = await AutoResumeJobUtil.CancelQueuedResumeJob(scheduler, jobKey);
        if (cancelAutoResume) { AuditJobSafe(jobKey, "cancel existing auto resume"); }
        return cancelAutoResume;
    }

    private async Task<ITrigger> GetTriggerById(string? triggerId)
    {
        if (string.IsNullOrWhiteSpace(triggerId))
        {
            throw new RestValidationException("triggerId", "triggerId is required");
        }

        var scheduler = await GetScheduler();
        var keys = await scheduler.GetTriggerKeys(GroupMatcher<TriggerKey>.AnyGroup());

        foreach (var k in keys)
        {
            var triggerDetails = await scheduler.GetTrigger(k);
            if (triggerDetails != null && GetTriggerId(triggerDetails) == triggerId)
            {
                return triggerDetails;
            }
        }

        throw new RestNotFoundException($"trigger with id '{triggerId}' does not exist");
    }

    private async Task<TriggerRowDetails> GetTriggerDetails(ITrigger trigger)
    {
        var result = new TriggerRowDetails();
        var scheduler = await GetScheduler();

        if (trigger is ISimpleTrigger t1)
        {
            var simpleTrigger = await Mapper.MapSimpleTriggerDetails(t1, scheduler);
            result.SimpleTriggers.Add(simpleTrigger);
        }
        else
        {
            if (trigger is ICronTrigger t2)
            {
                var cronTrigger = await Mapper.MapCronTriggerDetails(t2, scheduler);
                result.CronTriggers.Add(cronTrigger);
            }
        }

        return result;
    }

    private async Task<TriggerRowDetails> GetTriggersDetails(JobKey jobKey)
    {
        await JobKeyHelper.ValidateJobExists(jobKey);
        var result = new TriggerRowDetails();
        var scheduler = await GetScheduler();
        var triggers = await scheduler.GetTriggersOfJob(jobKey);

        foreach (var t in triggers)
        {
            if (t is ISimpleTrigger t1)
            {
                var simpleTrigger = await Mapper.MapSimpleTriggerDetails(t1, scheduler);
                result.SimpleTriggers.Add(simpleTrigger);
            }
            else
            {
                if (t is ICronTrigger t2)
                {
                    var cronTrigger = await Mapper.MapCronTriggerDetails(t2, scheduler);
                    result.CronTriggers.Add(cronTrigger);
                }
            }
        }

        return result;
    }
}