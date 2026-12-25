using CommonJob;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.API.Common;
using Planar.API.Common.Entities;
using Planar.Common;
using Planar.Common.Exceptions;
using Planar.Service.API.Helpers;
using Planar.Service.Data;
using Planar.Service.Exceptions;
using Planar.Service.General;
using Planar.Service.Model;
using Planar.Service.Validation;
using Quartz;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.API;

public partial class JobDomain
{
    private const string trigger = "trigger";
    private const string group = "group";
    private const string name = "name";
    private const string props = "properties";
    private const string global_config_keys = "global config keys";
    private static readonly string[] _cronValues = ["auto", "donothing", "fireandproceed", "ignoremisfires"];

    private static readonly string[] _simpleValues = ["auto", "firenow", "ignoremisfires", "nextwithexistingcount", "nextwithremainingcount", "nowwithexistingcount", "nowwithremainingcount"];
    private static readonly DateTimeOffset DelayStartTriggerDateTime = new(DateTime.Now.AddSeconds(3));

    public static void ValidateDataMap(Dictionary<string, string?>? data, string title)
    {
        if (data == null) { return; }

        var dataCount = CountUserJobDataItems(data);
        if (dataCount > Consts.MaximumJobDataItems)
        {
            throw new RestValidationException("key", $"{title} data has more then {Consts.MaximumJobDataItems} items ({data.Count})".Trim(), ErrorCodes.Job.MaxJobDataItems);
        }

        if (data.Any(item => string.IsNullOrWhiteSpace(item.Key)))
        {
            throw new RestValidationException("key", $"{title} data key must have value".Trim(), ErrorCodes.Job.JobDataKeyEmpty);
        }

        foreach (var item in data)
        {
            ValidateRange(item.Key, 1, 200, "key", $"{title} data".Trim());
            ValidateMaxLength(item.Value, 1000, "value", $"{title} data".Trim());
        }

        var invalidKeys = data
                .Where(item => !Consts.IsDataKeyValid(item.Key))
                .Select(item => item.Key)
                .ToList();

        if (invalidKeys.Count > 0)
        {
            var keys = string.Join(',', invalidKeys);
            throw new RestValidationException("key", $"{title} data key(s) '{keys}' is invalid", ErrorCodes.Job.JobDataKeyInvalid);
        }
    }

    public async Task<PlanarIdResponse> AddRoute(HttpContext httpContext)
    {
        var contentType = httpContext.Request.ContentType ?? string.Empty;
        if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            var entity = await httpContext.Request.ReadFromJsonAsync<SetJobPathRequest>(httpContext.RequestAborted);
            ArgumentNullException.ThrowIfNull(entity);
            var validator = Resolve<IValidator<SetJobPathRequest>>();
            await validator.ValidateAndThrowAsync(entity, httpContext.RequestAborted);
            return await Add(entity);
        }
        else if (contentType.Contains("yaml", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = new StreamReader(httpContext.Request.Body);
            var yml = await reader.ReadToEndAsync(httpContext.RequestAborted);
            return await Add(yml);
        }

        throw new RestValidationException("contentType", $"Unsupported content type: {contentType}", ErrorCodes.General.ContentTypeNotSupported);
    }

    private static void AddAuthor(SetJobRequest metadata, IJobDetail job)
    {
        if (string.IsNullOrEmpty(metadata.Author)) { return; }
        job.JobDataMap[Consts.Author] = metadata.Author;
    }

    private static void AddCircuitBreaker(SetJobRequest metadata, IJobDetail job)
    {
        if (!metadata.CircuitBreaker.Enabled) { return; }
        job.JobDataMap[Consts.CircuitBreaker] = metadata.CircuitBreaker.ToString();
    }

    private static void AddLogRetentionDays(SetJobRequest metadata, IJobDetail job)
    {
        if (metadata.LogRetentionDays == null) { return; }
        job.JobDataMap[Consts.LogRetentionDays] = metadata.LogRetentionDays.Value.ToString();
    }

    private static void BuildCronSchedule(CronScheduleBuilder builder, JobCronTriggerMetadata trigger)
    {
        if (string.IsNullOrWhiteSpace(trigger.MisfireBehavior)) { return; }

        var value = trigger.MisfireBehavior.ToLower().Replace(" ", string.Empty);
        switch (value)
        {
            case "donothing":
                builder.WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing);
                break;

            case "fireandproceed":
                builder.WithMisfireInstruction(CronTriggerMisfireInstruction.FireAndProceed);
                break;

            case "ignoremisfires":
                builder.WithMisfireInstruction(CronTriggerMisfireInstruction.IgnoreMisfires);
                break;

            case "auto":
                builder.WithMisfireInstruction(CronTriggerMisfireInstruction.SmartPolicy);
                break;

            default:
                break;
        }
    }

    private static void BuildJobData(SetJobRequest metadata, IJobDetail job)
    {
        if (metadata.JobData == null) { return; }
        foreach (var item in metadata.JobData)
        {
            job.JobDataMap[item.Key] = item.Value ?? string.Empty;
        }
    }

    // JobType+Concurrent, JobGroup, JobName, Description, Durable
    private static IJobDetail BuildJobDetails(SetJobDynamicRequest request, JobKey jobKey)
    {
        var jobType = GetJobType(request);
        var jobBuilder = JobBuilder.Create()
            .OfType(jobType)
            .WithIdentity(jobKey)
            .WithDescription(request.Description)
            .RequestRecovery();

        if (request.Durable.GetValueOrDefault())
        {
            jobBuilder = jobBuilder.StoreDurably(true);
        }

        var job = jobBuilder.Build();
        return job;
    }

    private static void BuildSimpleSchedule(SimpleScheduleBuilder builder, JobSimpleTriggerMetadata trigger)
    {
        // Interval
        builder = builder.WithInterval(trigger.Interval);

        // Repeat
        if (trigger.RepeatCount.HasValue)
        {
            builder = builder.WithRepeatCount(trigger.RepeatCount.Value);
        }
        else
        {
            builder = builder.RepeatForever();
        }

        // MisfireBehavior
        if (!string.IsNullOrEmpty(trigger.MisfireBehavior))
        {
            var value = trigger.MisfireBehavior.ToLower().Replace(" ", string.Empty);
            switch (value)
            {
                case "firenow":
                    builder.WithMisfireInstruction(SimpleTriggerMisfireInstruction.FireNow);
                    break;

                case "ignoremisfires":
                    builder.WithMisfireInstruction(SimpleTriggerMisfireInstruction.IgnoreMisfires);
                    break;

                case "nextwithexistingcount":
                    builder.WithMisfireInstruction(SimpleTriggerMisfireInstruction.NextWithExistingCount);
                    break;

                case "nextwithremainingcount":
                    builder.WithMisfireInstruction(SimpleTriggerMisfireInstruction.NextWithRemainingCount);
                    break;

                case "nowwithexistingcount":
                    builder.WithMisfireInstruction(SimpleTriggerMisfireInstruction.NowWithExistingCount);
                    break;

                case "nowwithremainingcount":
                    builder.WithMisfireInstruction(SimpleTriggerMisfireInstruction.NowWithRemainingCount);
                    break;

                case "auto":
                    builder.WithMisfireInstruction(SimpleTriggerMisfireInstruction.SmartPolicy);
                    break;

                default:
                    break;
            }
        }
    }

    private static List<ITrigger> BuildTriggers(SetJobRequest job, string jobId)
    {
        var quartzTriggers1 = BuildTriggerWithSimpleSchedule(job.SimpleTriggers, jobId);
        var quartzTriggers2 = BuildTriggerWithCronSchedule(job.CronTriggers, jobId);
        var allTriggers = new List<ITrigger>();
        if (quartzTriggers1 != null) { allTriggers.AddRange(quartzTriggers1); }
        if (quartzTriggers2 != null) { allTriggers.AddRange(quartzTriggers2); }
        return allTriggers;
    }

    private static IEnumerable<ITrigger> BuildTriggerWithCronSchedule(List<JobCronTriggerMetadata> triggers, string jobId)
    {
        if (triggers.IsNullOrEmpty()) { return []; }

        var result = triggers.Select(t =>
        {
            var the_trigger = GetBaseTriggerBuilder(t, jobId)
                .WithCronSchedule(t.CronExpression, c => BuildCronSchedule(c, t));

            return the_trigger.Build();
        });

        return result;
    }

    private static IEnumerable<ITrigger> BuildTriggerWithSimpleSchedule(List<JobSimpleTriggerMetadata> triggers, string jobId)
    {
        if (triggers.IsNullOrEmpty()) { return []; }

        var result = triggers.Select(t =>
        {
            var the_trigger = GetBaseTriggerBuilder(t, jobId);

            if (t.Start == null)
            {
                the_trigger = the_trigger.StartAt(DelayStartTriggerDateTime);
            }
            else
            {
                the_trigger = the_trigger.StartAt(new DateTimeOffset(t.Start.Value));
            }

            if (t.End != null)
            {
                the_trigger = the_trigger.EndAt(new DateTimeOffset(t.End.Value));
            }

            the_trigger = the_trigger.WithSimpleSchedule(s => BuildSimpleSchedule(s, t));

            return the_trigger.Build();
        });

        return result;
    }

    private static string GenerateJobId(IJobDetail job)
    {
        // job id
        var id = ServiceUtil.GenerateId();
        job.JobDataMap.Add(Consts.JobId, id);

        return id ?? string.Empty;
    }

    private static TriggerBuilder<IJob> GetBaseTriggerBuilder(BaseTrigger jobTrigger, string jobId)
    {
        var id =
            string.IsNullOrEmpty(jobTrigger.Id) ?
            ServiceUtil.GenerateId() :
            jobTrigger.Id;

        var the_trigger = TriggerBuilder.Create();
        jobTrigger.Group = jobId;
        the_trigger = the_trigger.WithIdentity(jobTrigger.Name ?? string.Empty, jobTrigger.Group);

        // Priority
        if (jobTrigger.Priority.HasValue)
        {
            the_trigger = the_trigger.WithPriority(jobTrigger.Priority.Value);
        }

        // Calendar
        if (jobTrigger.Calendar.HasValue())
        {
            the_trigger = the_trigger.WithCalendarName(jobTrigger.Calendar);
        }

        // Data
        jobTrigger.TriggerData ??= [];

        if (jobTrigger.TriggerData.Count > 0)
        {
            var dictionary = jobTrigger.TriggerData.ToDictionary(item => item.Key, item => (object?)item.Value);
            the_trigger = the_trigger.UsingJobData(new JobDataMap(dictionary));
        }

        // Data --> TriggerId
        the_trigger = the_trigger.UsingJobData(Consts.TriggerId, id);

        // Data --> TriggerTimeout
        if (jobTrigger.Timeout.HasValue)
        {
            var timeoutValue = jobTrigger.Timeout.Value.Ticks.ToString();
            the_trigger = the_trigger.UsingJobData(Consts.TriggerTimeout, timeoutValue);
        }

        // Data --> Retry span, Max retries
        if (jobTrigger.RetrySpan.HasValue)
        {
            the_trigger = the_trigger.UsingJobData(Consts.RetrySpan, jobTrigger.RetrySpan.Value.ToSimpleTimeString());
        }

        // Data --> Max retries
        if (jobTrigger.MaxRetries.HasValue)
        {
            the_trigger = the_trigger.UsingJobData(Consts.MaxRetries, jobTrigger.MaxRetries.Value.ToString());
        }

        if (!string.IsNullOrWhiteSpace(jobTrigger.PreferredNode))
        {
            var node = PreferredNode.For(jobTrigger.PreferredNode);
            the_trigger = the_trigger.WithPreferredNode(node);
        }

        return the_trigger;
    }

    private static SetJobDynamicRequest GetJobDynamicRequest(string yml)
    {
        SetJobDynamicRequest dynamicRequest;

        try
        {
            dynamicRequest = YmlUtil.Deserialize<SetJobDynamicRequest>(yml);
            ValidateUnmatched<SetJobDynamicRequest>(yml);
        }
        catch (Exception ex)
        {
            throw new RestValidationException("path", $"fail to read yml job file definition. error: {ex.Message}", ErrorCodes.Job.YamlFileInvalid);
        }

        return dynamicRequest;
    }

    private static string GetJobFileFullName(IJobFileRequest request)
    {
        if (request.JobFilePath == null) { return string.Empty; }
        var filename = ServiceUtil.GetJobFilename(null, request.JobFilePath);
        return filename;
    }

    private static Type GetJobType(SetJobRequest job)
    {
        string typeName;
        Assembly assembly;

        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(job.JobType);
            var type = ServiceUtil.JobTypes.FirstOrDefault(t => string.Equals(t.Name, job.JobType, StringComparison.OrdinalIgnoreCase));
            ArgumentNullException.ThrowIfNull(type);
            assembly = type.Assembly;
        }
        catch (Exception)
        {
            throw new RestValidationException("jobType", $"type {job.JobType} is not supported", ErrorCodes.Job.JobTypeNotSupported);
        }

        if (job.Concurrent)
        {
            typeName = $"Planar.{job.JobType}Concurrent";
        }
        else
        {
            typeName = $"Planar.{job.JobType}NoConcurrent";
        }

        try
        {
            var type = assembly.GetType(typeName);
            return type ?? throw new RestValidationException("jobType", $"type {job.JobType} is not supported", ErrorCodes.Job.JobTypeNotSupported);
        }
        catch (Exception ex)
        {
            throw new RestGeneralException($"fail to get type {job.JobType} from assembly {assembly.FullName} ({ex.Message})");
        }
    }

    private static string? GetJopPropertiesYml(SetJobDynamicRequest request)
    {
        if (request.Properties == null)
        {
            return null;
        }

        var yml = YmlUtil.Serialize(request.Properties);
        return yml;
    }

    private static string? GetJobGlobalConfigKeysYml(SetJobDynamicRequest request)
    {
        if (request.GlobalConfigKeys == null)
        {
            return null;
        }

        if (request.GlobalConfigKeys.Count == 0) { return string.Empty; }

        var yml = YmlUtil.Serialize(request.GlobalConfigKeys.OrderBy(g => g));
        return yml;
    }

    private static bool IsRegexMatch(Regex regex, string? value)
    {
        if (value == null) { return true; }
        return regex.IsMatch(value);
    }

    private static void TrimTriggerProperties(ITriggersContainer container)
    {
        container.SimpleTriggers?.ForEach(t =>
        {
            t.Name = t.Name.SafeTrim();
            t.Group = t.Group.SafeTrim();
            t.Calendar = t.Calendar.SafeTrim();
        });
        container.CronTriggers?.ForEach(t =>
        {
            t.Name = t.Name.SafeTrim();
            t.Group = t.Group.SafeTrim();
            t.Calendar = t.Calendar.SafeTrim();
        });
    }

    private static void ValidateCronExpression(ITriggersContainer container)
    {
        container.CronTriggers?.ForEach(t =>
        {
            if (string.IsNullOrEmpty(t.CronExpression)) { throw new RestValidationException("cron expression", "cron expression is mandatory in cron trigger"); }
            if (!ValidationUtil.IsValidCronExpression(t.CronExpression)) { throw new RestValidationException("cron expression", $"cron expression '{t.CronExpression}' is invalid"); }
        });
    }

    private static async Task<JobKey> ValidateJobMetadata(SetJobRequest metadata, IScheduler scheduler)
    {
        metadata.JobData ??= [];
        metadata.SimpleTriggers ??= [];
        metadata.CronTriggers ??= [];

        #region Trim

        metadata.Name = metadata.Name.SafeTrim() ?? string.Empty;
        metadata.Group = metadata.Group.SafeTrim();
        metadata.Description = metadata.Description.SafeTrim();
        metadata.JobType = metadata.JobType.SafeTrim();

        #endregion Trim

        #region Mandatory

        if (string.IsNullOrWhiteSpace(metadata.Name)) throw new RestValidationException(name, "job name is mandatory");
        if (string.IsNullOrWhiteSpace(metadata.JobType)) throw new RestValidationException("type", "job type is mandatory");

        #endregion Mandatory

        #region JobType

        if (!ServiceUtil.JobTypeNames.Contains(metadata.JobType))
        {
            throw new RestValidationException("job type", $"job type '{metadata.JobType}' is not supported");
        }

        #endregion JobType

        #region Valid Name & Group

        ValidateNameAndGroup(metadata.Name, metadata.Group);

        #endregion Valid Name & Group

        #region Max Chars / Value

        ValidateRangeValue(metadata.LogRetentionDays, 1, 1000, "log retention days", "job");
        ValidateMaxLength(metadata.Author, 200, "author", "job");
        ValidateMaxLength(metadata.Description, 100, "description", "job");

        if (metadata.LogRetentionDays.GetValueOrDefault() > AppSettings.Retention.JobLogRetentionDays)
        {
            throw new RestValidationException("log retention days", $"log retention days can not be greater than {AppSettings.Retention.JobLogRetentionDays} (global app settings)");
        }

        #endregion Max Chars / Value

        #region JobData

        if (metadata.JobData != null && metadata.JobData.Count != 0 && metadata.Concurrent)
        {
            throw new RestValidationException("concurrent", $"job with concurrent=true can not have data. persist data with concurrent running may cause unexpected results");
        }

        ValidateDataMap(metadata.JobData, "job");

        #endregion JobData

        #region Circuit Breaker

        if (metadata.CircuitBreaker.Enabled)
        {
            ValidateRangeValue(metadata.CircuitBreaker.FailureThreshold, 2, 100, "failure threshold", "circuit breaker");
            ValidateRangeValue(metadata.CircuitBreaker.SuccessThreshold, 1, 100, "success threshold", "circuit breaker");
            ValidateMinMinutes(metadata.CircuitBreaker.PauseSpan, 5, "span value", "circuit breaker");

            if (metadata.CircuitBreaker.SuccessThreshold >= metadata.CircuitBreaker.FailureThreshold)
            {
                throw new RestValidationException(
                    nameof(metadata.CircuitBreaker.SuccessThreshold).ToLower(),
                    $"circuit breaker success threshold value is invalid. success threshold must be less than failure threshold");
            }
        }

        #endregion Circuit Breaker

        var triggersCount = metadata.CronTriggers?.Count + metadata.SimpleTriggers?.Count;
        if (triggersCount == 0 && metadata.Durable == false)
        {
            throw new RestValidationException("durable", $"job without any trigger must be durable. set the durable property to true or add at least one trigger");
        }

        await ValidateTriggerMetadata(metadata, scheduler);

        var jobKey =
            JobKeyHelper.GetJobKey(metadata) ??
            throw new RestGeneralException($"fail to create job key from job group '{metadata.Group}' and job name '{metadata.Name}'");

        return jobKey;
    }

    private static void ValidateNameAndGroup(string jobName, string? jobGroup)
    {
        ValidateRange(jobName, 2, 50, name, "job");
        ValidateRange(jobGroup, 2, 50, group, "job");

        if (!IsRegexMatch(JobConsts.JobNameRegex, jobName))
        {
            throw new RestValidationException(name, $"job name '{jobName}' is invalid. use only alphanumeric, dashes & underscore");
        }

        if (!IsRegexMatch(JobConsts.JobNameRegex, jobGroup))
        {
            throw new RestValidationException(group, $"job group '{jobGroup}' is invalid. use only alphanumeric, dashes & underscore");
        }

        if (Consts.PreserveGroupNames.Contains(jobGroup))
        {
            throw new RestValidationException(group, $"job group '{jobGroup}' is invalid (preserved value)");
        }
    }

    private static void ValidateMandatoryTriggerProperties(ITriggersContainer container)
    {
        container.SimpleTriggers?.ForEach(t =>
        {
            t.TriggerData ??= [];
            if (string.IsNullOrEmpty(t.Name)) throw new RestValidationException(name, "trigger name is mandatory");

            var emptyKeys = t.TriggerData.Any(item => string.IsNullOrWhiteSpace(item.Key));
            if (emptyKeys) throw new RestValidationException("key", "trigger data key must have value");
        });
        container.CronTriggers?.ForEach(t =>
        {
            t.TriggerData ??= [];
            if (string.IsNullOrEmpty(t.Name)) throw new RestValidationException(name, "trigger name is mandatory");
        });
    }

    private static void ValidateMaxCharsTiggerProperties(TriggerPool pool)
    {
        foreach (var t in pool.Triggers)
        {
            t.TriggerData ??= [];
            ValidateRange(t.Name, 5, 50, name, trigger);
            ValidateRange(t.Group, 1, 50, group, trigger);
            ValidateMaxLength(t.Calendar, 50, "calendar", trigger);
            ValidateRangeValue(t.MaxRetries, 1, 100, "max retries", trigger);
        }
    }

    private static void ValidatePreserveWordsTriggerProperties(TriggerPool pool)
    {
        foreach (var t in pool.Triggers)
        {
            t.TriggerData ??= [];
            if (Consts.PreserveGroupNames.Contains(t.Group)) { throw new RestValidationException(group, $"trigger group '{t.Group}' is invalid (preserved value)"); }
            if (t.Name != null && t.Name.StartsWith(Consts.RetryTriggerNamePrefix)) { throw new RestValidationException(name, $"trigger name '{t.Name}' has invalid prefix"); }
            ValidateDataMap(t.TriggerData, trigger);
        }
    }

    private static void ValidateRequestNoNull(object request)
    {
        if (request == null)
        {
            throw new RestValidationException("request", "request is null");
        }
    }

    private static async Task ValidateTriggerCalendar(TriggerPool pool, IScheduler scheduler)
    {
        var calendars = await scheduler.GetCalendarNames();

        foreach (var t in pool.Triggers)
        {
            if (string.IsNullOrEmpty(t.Calendar)) { continue; }
            var existsCalendarName = calendars.FirstOrDefault(c => string.Equals(c, t.Calendar, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrEmpty(existsCalendarName))
            {
                throw new RestValidationException(nameof(t.Calendar), $"calendar name '{t.Calendar}' is not exists");
            }

            t.Calendar = existsCalendarName;
        }
    }

    private static void ValidateTriggerPreferredNode(TriggerPool pool)
    {
        foreach (var t in pool.Triggers)
        {
            if (string.IsNullOrWhiteSpace(t.PreferredNode))
            {
                t.PreferredNode = null;
                continue;
            }

            t.PreferredNode = t.PreferredNode.Trim();
            if (t.PreferredNode == "*") { continue; }
            if (!Common.Validation.ValidationUtil.IsValidNodeInstanceId(t.PreferredNode))
            {
                throw new RestValidationException(nameof(t.PreferredNode), $"preferred node '{t.PreferredNode}' is not valid. must be 3 to 50 characters. valid values are: a-z, A-Z, 0-9, -, _");
            }
        }
    }

    private static void ValidateTriggerInterval(ITriggersContainer container)
    {
        container.SimpleTriggers?.ForEach(t =>
        {
            if ((t.RepeatCount is null || t.RepeatCount >= 0) && t.Interval.TotalSeconds < 60)
            {
                throw new RestValidationException("interval", $"interval has invalid value. interval must be greater or equals to 1 minute", ErrorCodes.Trigger.InvalidInterval);
            }
        });
    }

    private static async Task ValidateTriggerMetadata(ITriggersContainer container, IScheduler scheduler)
    {
        var pool = new TriggerPool(container);
        TrimTriggerProperties(container);
        ValidateMandatoryTriggerProperties(container);
        ValidateTriggerNameProperties(pool);
        ValidateMaxCharsTiggerProperties(pool);
        ValidatePreserveWordsTriggerProperties(pool);
        ValidateTriggerPriority(pool);
        ValidateTriggerTimeout(pool);
        ValidateTriggerInterval(container);
        ValidateTriggerRepeatCount(container);
        ValidateTriggerRetry(pool);
        ValidateTriggerStartEnd(container);
        ValidateCronExpression(container);
        ValidateTriggerMisfireBehavior(container);
        await ValidateTriggerCalendar(pool, scheduler);
        ValidateTriggerPreferredNode(pool);
    }

    private static void ValidateTriggerMisfireBehavior(ITriggersContainer container)
    {
        container.SimpleTriggers?.ForEach(t =>
        {
            if (t.MisfireBehavior.HasValue() && _simpleValues.NotContains(t.MisfireBehavior?.ToLower().Replace(" ", string.Empty)))
            {
                throw new RestValidationException("misfire behavior", $"value {t.MisfireBehavior} is not valid value for simple trigger misfire behavior");
            }
        });

        container.CronTriggers?.ForEach(t =>
        {
            if (t.MisfireBehavior.HasValue() && _cronValues.NotContains(t.MisfireBehavior?.ToLower().Replace(" ", string.Empty)))
            {
                throw new RestValidationException("misfire behavior", $"value {t.MisfireBehavior} is not valid value for cron trigger misfire behavior");
            }
        });
    }

    private static void ValidateTriggerNameProperties(TriggerPool pool)
    {
        foreach (var t in pool.Triggers)
        {
            ValidateTriggerName(t.Name, t.Group);
        }
    }

    private static void ValidateTriggerName(string? triggerName, string? triggerGroup)
    {
        ValidateRange(triggerName, 2, 50, name, trigger);
        ValidateRange(triggerName, 2, 50, group, trigger);
        if (!IsRegexMatch(JobConsts.JobNameRegex, triggerName)) throw new RestValidationException(name, $"trigger name '{triggerName}' is invalid. use only alphanumeric, dashes & underscore");
        if (!IsRegexMatch(JobConsts.JobNameRegex, triggerGroup)) throw new RestValidationException(group, $"trigger group '{triggerGroup}' is invalid. use only alphanumeric, dashes & underscore");
    }

    private static void ValidateTriggerPriority(TriggerPool pool)
    {
        foreach (var t in pool.Triggers)
        {
            if (t.Priority < 0 || t.Priority > 100) { throw new RestValidationException("priority", $"priority has invalid value. priority must be between 0 to 100"); }
        }
    }

    private static void ValidateTriggerRepeatCount(ITriggersContainer container)
    {
        container.SimpleTriggers?.ForEach(t =>
        {
            if (t.RepeatCount < 0) { throw new RestValidationException("repeat count", "repeat count has invalid value. repeat count must be greater to 1"); }
        });
    }

    private static void ValidateTriggerRetry(TriggerPool pool)
    {
        foreach (var t in pool.Triggers)
        {
            if (t.MaxRetries < 1 || t.MaxRetries > 100) { throw new RestValidationException("max retries", $"max retries has invalid value. max retries must be between 1 to 100"); }

            if ((t.RetrySpan == null || t.RetrySpan == TimeSpan.Zero) && t.MaxRetries > 0) { throw new RestValidationException("retry span", $"retry span has invalid value. retry span must have value when max retries has value"); }
            if (t.RetrySpan.HasValue && t.RetrySpan.Value.TotalSeconds < 1) { throw new RestValidationException("retry span", $"retry span has invalid value. retry span must be greater or equals to 1 seconds"); }
            if (t.RetrySpan.HasValue && t.RetrySpan.Value.TotalDays > 1) { throw new RestValidationException("retry span", $"retry span has invalid value. retry span must be less then or equals to 1 day"); }
        }
    }

    private static void ValidateTriggerStartEnd(ITriggersContainer container)
    {
        container.SimpleTriggers?.ForEach(t =>
        {
            if (t.Start.HasValue && t.Start.Value.Date < DateTime.Now)
            {
                t.Start = DateTime.Now.Date.Add(t.Start.Value.TimeOfDay);
                if (t.Start < DateTime.Now)
                {
                    var interval = (int)Math.Floor(t.Interval.TotalSeconds);
                    var delta = Math.Floor(DateTimeOffset.UtcNow.Subtract(t.Start.Value.ToUniversalTime()).TotalSeconds);
                    var steps = (int)Math.Ceiling(delta / interval);
                    var increase = steps * interval;
                    t.Start = t.Start.Value.AddSeconds(increase);
                }
            }

            if (t.Start.HasValue && t.End.HasValue && t.Start.Value >= t.End.Value)
            {
                throw new RestValidationException("end", $"end time has invalid value. end time cannot be before/equals start time");
            }

            if (t.End.HasValue && t.End.Value <= DateTime.Now)
            {
                throw new RestValidationException("end", $"end time has invalid value. end time cannot be before/equals current server time");
            }
        });
    }

    private static void ValidateTriggerTimeout(TriggerPool pool)
    {
        foreach (var t in pool.Triggers)
        {
            if (t.Timeout.HasValue && t.Timeout.Value.TotalMinutes < 1) { throw new RestValidationException("timeout", $"timeout has invalid value. timeout must be greater or equals to 1 minute"); }
            if (t.Timeout.HasValue && t.Timeout.Value.TotalDays > 1) { throw new RestValidationException("timeout", $"timeout has invalid value. timeout must be less then or equals to 1 day"); }
        }
    }

    private async Task<PlanarIdResponse> Add(SetJobPathRequest request)
    {
        var dynamicRequest = await GetDynamicRequest(request);
        return await Add(dynamicRequest);
    }

    private async Task<PlanarIdResponse> Add(string yml)
    {
        var dynamicRequest = GetDynamicRequest(yml);
        return await Add(dynamicRequest);
    }

    private async Task<PlanarIdResponse> Add(SetJobDynamicRequest request)
    {
        // Validation
        ValidateRequestNoNull(request);
        var properties = await ValidateRequestProperties(request);
        ValidateGlobalConfigKeys(request);
        var scheduler = await GetScheduler();
        var jobKey = await ValidateJobMetadata(request, scheduler);
        await ValidateJobNotExists(jobKey);

        // Create Job (JobType+Concurrent, JobGroup, JobName, Description, Durable)
        var job = BuildJobDetails(request, jobKey);

        // Add: Author, CircuitBreaker, RetentionDays
        AddAuthor(request, job);
        AddCircuitBreaker(request, job);
        AddLogRetentionDays(request, job);

        // Build Data
        BuildJobData(request, job);

        // Create Job Id
        var id = GenerateJobId(job);

        // Build Triggers
        var triggers = BuildTriggers(request, id);

        // Create Job Properties
        var prop = await GetAndValidateJobProperty(request, job, id, properties);
        await SaveJobProperty(prop);

        try
        {
            // Schedule Job
            await scheduler.ScheduleJob(job, triggers, ScheduleJobOptions.Replacing);
        }
        catch (Exception ex)
        {
            // roll back
            await DeleteJobProperty(id);
            ValidateTriggerNeverFire(ex);
            throw;
        }

        AuditJobSafe(jobKey, "job added", request);
        SafeRefreshJobDetailsCache();

        // Return Id
        return new PlanarIdResponse { Id = id };
    }

    private async Task DeleteJobProperty(string id)
    {
        await using var scope = ServiceProvider.CreateAsyncScope();
        var dataLayer = scope.ServiceProvider.GetRequiredService<IJobData>();
        await dataLayer.DeleteJobProperty(id, CancellationToken.None);
    }

    private static async Task<JobProperty> GetAndValidateJobProperty(SetJobDynamicRequest request, IJobDetail job, string id, object? properties)
    {
        var property = await ConvertToDbJobProperty(request, job, id, properties);
        ValidateJobProperty(property);
        return property;
    }

    private async Task SaveJobProperty(JobProperty property)
    {
        await using var scope = ServiceProvider.CreateAsyncScope();
        var dataLayer = scope.ServiceProvider.GetRequiredService<IJobData>();
        await dataLayer.AddJobProperty(property);
    }

    private static async Task<JobProperty> ConvertToDbJobProperty(SetJobDynamicRequest request, IJobDetail job, string id, object? properties)
    {
        var jobPropertiesYml = GetJopPropertiesYml(request);
        var jobGlobalConfigKeysYml = GetJobGlobalConfigKeysYml(request);
        var jobType = SchedulerUtil.GetJobTypeName(job);
        string? resourceNames = null;
        if (properties is IResourceJobProperties resourceProperties)
        {
            resourceNames = YmlUtil.Serialize(resourceProperties.ResourceNames.OrderBy(r => r));
        }

        var property = new JobProperty
        {
            JobId = id,
            Properties = jobPropertiesYml,
            GlobalConfigKeys = jobGlobalConfigKeysYml,
            JobType = jobType,
            ResourcesKeys = resourceNames
        };

        return property;
    }

    private static void ValidateJobProperty(JobProperty property)
    {
        if (string.Equals(property.JobType, nameof(PlanarJob), StringComparison.OrdinalIgnoreCase)) { return; }
        if (!string.IsNullOrWhiteSpace(property.GlobalConfigKeys))
        {
            throw new RestValidationException(global_config_keys, $"{global_config_keys} is not valid field of {property.JobType} job type");
        }
    }

    private static void ValidateJobProperty(SetJobDynamicRequest request)
    {
        if (string.Equals(request.JobType, nameof(PlanarJob), StringComparison.OrdinalIgnoreCase)) { return; }
        if (request.GlobalConfigKeys.Count > 0)
        {
            throw new RestValidationException(global_config_keys, $"{global_config_keys} is not valid field of {request.JobType} job type");
        }
    }

    private async Task<string> GetJobFileContent(IJobFileRequest request)
    {
        await ValidateJobFileExists(request);
        string yml;
        var filename = GetJobFileFullName(request);
        try
        {
            yml = await File.ReadAllTextAsync(filename);
        }
        catch (Exception ex)
        {
            throw new RestGeneralException($"fail to read file: {filename}", ex);
        }

        return yml;
    }

    private async Task ValidateJobFileExists(IJobFileRequest request)
    {
        ValidateRequestNoNull(request);
        await ValidateFileExists(request.JobFilePath);
    }

    private async Task ValidateFileExists(string filename)
    {
        try
        {
            ServiceUtil.ValidateJobFileExists(filename);
            var util = ServiceProvider.GetRequiredService<ClusterUtil>();
            await util.ValidateJobFileExists(filename);
        }
        catch (PlanarException ex)
        {
            throw new RestValidationException("folder", ex.Message);
        }
    }

    private async Task ValidateJobNotExists(JobKey jobKey)
    {
        var scheduler = await GetScheduler();
        var exists = await scheduler.GetJobDetail(jobKey);

        if (exists != null)
        {
            throw new RestConflictException($"job with name: {jobKey.Name} and group: {jobKey.Group} already exists");
        }
    }

    private async Task<object?> ValidateJobProperties<TProperties>(string? yml)
        where TProperties : class
    {
        if (yml == null)
        {
            throw new RestValidationException(props, "properties is null or empty");
        }

        var properties = YmlUtil.Deserialize<TProperties>(yml) ??
            throw new RestValidationException(props, "properties is null or empty");

        var validator = ServiceProvider.GetService<IValidator<TProperties>>();

        if (validator == null)
        {
            Logger.LogWarning("Job properties of type {PropertyType} has no registered validation in DI. validation skipped", typeof(TProperties).FullName);
            return properties;
        }

        await validator.ValidateAndThrowAsync(properties);

        if (properties is IJobPropertiesWithFiles propertiesWithFiles)
        {
            foreach (var item in propertiesWithFiles.Files)
            {
                await ValidateFileExists(item);
            }
        }

        return properties;
    }

    private static void ValidateGlobalConfigKeysInner(SetJobDynamicRequest request)
    {
        if (request.GlobalConfigKeys == null) { return; }
        if (request.GlobalConfigKeys.Count == 0) { return; }
        if (request.GlobalConfigKeys.Count > 40)
        {
            throw new RestValidationException(global_config_keys, $"total count of {global_config_keys} ({request.GlobalConfigKeys.Count}) must be up to 40 items");
        }

        var longKeys = request.GlobalConfigKeys
            .Where(k => k.Length > 50);

        if (longKeys.Any())
        {
            var longKeysTitle = string.Join(',', longKeys);
            throw new RestValidationException(global_config_keys, $"global config key(s) {longKeysTitle} has more the 50 chars");
        }

        var duplicates = request.GlobalConfigKeys
            .GroupBy(r => r)
            .Where(r => r.Count() > 1)
            .Select(r => r.Key);

        if (duplicates.Any())
        {
            var duplicatesTitle = string.Join(',', duplicates);
            throw new RestValidationException(global_config_keys, $"global config key(s) {duplicatesTitle} appear more than once. they are duplicates");
        }

        var notExistsKeys = request.GlobalConfigKeys.Where(gc => !Global.GlobalConfig.ContainsKey(gc)).ToList();
        if (notExistsKeys.Count > 0)
        {
            var notExistsKeysTitle = string.Join(',', notExistsKeys.Select(k => $"'{k}'"));
            throw new RestValidationException(global_config_keys, $"global config key(s) {notExistsKeysTitle} do not exist");
        }
    }

    private async Task<object?> ValidatePropertiesInner(SetJobDynamicRequest request)
    {
        var yml = GetJopPropertiesYml(request);
        if (yml == null) { return null; }

        object? properties = null;

        switch (request.JobType)
        {
            case nameof(PlanarJob):
                properties = await ValidateJobProperties<PlanarJobProperties>(yml);
                ValidateUnmatched<PlanarJobProperties>(yml);
                break;

            case nameof(ProcessJob):
                properties = await ValidateJobProperties<ProcessJobProperties>(yml);
                ValidateUnmatched<ProcessJobProperties>(yml);
                break;

            case nameof(SqlJob):
                properties = await ValidateJobProperties<SqlJobProperties>(yml);
                ValidateUnmatched<SqlJobProperties>(yml);
                break;

            case nameof(RestJob):
                properties = await ValidateJobProperties<RestJobProperties>(yml);
                ValidateUnmatched<RestJobProperties>(yml);
                break;

            case nameof(SqlTableReportJob):
                properties = await ValidateJobProperties<SqlTableReportJobProperties>(yml);
                ValidateUnmatched<SqlTableReportJobProperties>(yml);
                break;

            case nameof(SequenceJob):
                properties = await ValidateJobProperties<SequenceJobProperties>(yml);
                ValidateUnmatched<SequenceJobProperties>(yml);
                break;

            default:
                Logger.LogError("Missing validation for job type {JobType} at ValidatePropertiesInner", request.JobType);
                break;
        }

        return properties;
    }

    private async Task<object?> ValidateRequestProperties(SetJobDynamicRequest request)
    {
        try
        {
            return await ValidatePropertiesInner(request);
        }
        catch (ValidationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new RestValidationException(props, $"fail to read/validate properties section. error: {ex.Message}");
        }
    }

    private static void ValidateGlobalConfigKeys(SetJobDynamicRequest request)
    {
        try
        {
            ValidateGlobalConfigKeysInner(request);
        }
        catch (Exception ex)
        {
            throw new RestValidationException(props, $"fail to read/validate global config keys section. error: {ex.Message}");
        }
    }

    private struct TriggerPool
    {
        public TriggerPool(ITriggersContainer container)
        {
            var temp = new List<BaseTrigger>();
            if (container.SimpleTriggers != null) { temp.AddRange(container.SimpleTriggers); }
            if (container.CronTriggers != null) { temp.AddRange(container.CronTriggers); }
            Triggers = temp;
        }

        public IEnumerable<BaseTrigger> Triggers { get; private set; }
    }
}