using Microsoft.Extensions.Logging;
using Planar;
using Planar.Common;
using Planar.Common.Exceptions;
using Planar.Common.Helpers;
using Planar.Service.API.Helpers;
using Planar.Service.General;
using Quartz;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using IJobExecutionContext = Quartz.IJobExecutionContext;

namespace CommonJob;

public abstract class BaseCommonJob(JobMonitorUtil jobMonitorUtil, IJobHistoryPersistenceDataLayer historyDal, ILogger logger) : IDisposable
{
    protected const string errorMessage = "fail at {Source} with job {Group}.{Name}";

    protected readonly string Separator = string.Empty.PadLeft(40, '-');
    protected CancellationTokenSource? _executionTokenSource;
    private bool _disposed;
    private CancellationTokenSource? _durationTokenSource;
    private JobLogBroker _messageBroker = null!;
    protected PeriodicTimer? _persistTimer;
    protected JobFinishStatus FinishStatus { get; set; } = JobFinishStatus.Unknown;
    protected JobLogBroker MessageBroker => _messageBroker;
    protected IMonitorUtil MonitorUtil => jobMonitorUtil.MonitorUtil;
    protected IEnumerable<string>? _globalConfigKeys;

    protected IDictionary<string, string?> Settings { get; private set; } = new Dictionary<string, string?>();

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    internal void SetSettings(IDictionary<string, string?> settings)
    {
        Settings = settings;
    }

    internal void SetMessageBroker(JobLogBroker messageBroker)
    {
        _messageBroker = messageBroker;
    }

    protected static void SafeInvoke(Action action)
    {
        try
        {
            action.Invoke();
        }
        catch
        {
            DoNothingMethod();
        }
    }

    protected async static Task SafeInvoke(Func<Task> func)
    {
        try
        {
            await func.Invoke();
        }
        catch
        {
            DoNothingMethod();
        }
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            if (disposing)
            {
                _durationTokenSource?.Dispose();
                _executionTokenSource?.Dispose();
                _messageBroker?.Dispose();
            }
            _disposed = true;
        }
    }

    protected void HandleException(IJobExecutionContext context, Exception ex)
    {
        FinishStatus = JobFinishStatus.Failure;

        var metadata = JobExecutionMetadata.GetInstance(context);
        if (ex is TargetInvocationException)
        {
            metadata.UnhandledException = ex.InnerException;
        }
        else
        {
            metadata.UnhandledException = ex;
        }
    }

    protected void HandleSuccess()
    {
        FinishStatus = JobFinishStatus.Success;
    }

    protected void SafeScan(MonitorEvents @event, IJobExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            MonitorUtil.Scan(@event, context, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            var source = nameof(SafeScan);
            logger.LogCritical(ex, "Error handle {Source}: {Message}", source, ex.Message);
        }
    }

    protected Task SafeStartMonitorDuration(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            return StartMonitorDuration(context, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "Error start monitor duration: {Message}", ex.Message);
            return Task.CompletedTask;
        }
    }

    protected async Task StartMonitorDuration(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        const int maxMonitor = 10;
        var minutes = await jobMonitorUtil.MonitorDurationCache.GetMonitorMinutes(context);
        if (minutes.Count == 0) { return; }
        if (minutes.Count > maxMonitor)
        {
            minutes = [.. minutes.Take(maxMonitor)];
            MessageBroker.AppendLog(LogLevel.Information, Separator);
            MessageBroker.AppendLog(LogLevel.Warning, $"this job has more then {maxMonitor} duration limit monitors");
            MessageBroker.AppendLog(LogLevel.Warning, $"only following limits (in minutes) will be monitored: {string.Join(",", minutes.OrderBy(m => m))}");
            MessageBroker.AppendLog(LogLevel.Information, Separator);
        }

        _durationTokenSource = new();

        foreach (var min in minutes)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(min * 60_000, _durationTokenSource.Token);
                    if (_durationTokenSource?.IsCancellationRequested ?? true) { return; }
                    SafeScan(MonitorEvents.ExecutionDurationGreaterThanxMinutes, context, cancellationToken);
                }
                catch (TaskCanceledException)
                {
                    // *** DO NOTHING ***
                }
            }, cancellationToken);
        }
    }

    protected void StopMonitorDuration()
    {
        _durationTokenSource?.Cancel();
        _durationTokenSource?.Dispose();
        _durationTokenSource = null;
    }

    protected async Task WaitForJobTask(IJobExecutionContext context, Task task, CancellationToken cancellationToken)
    {
        try
        {
            await task.WaitAsync(_executionTokenSource?.Token ?? default);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (TaskCanceledException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                MessageBroker.AppendLog(LogLevel.Error, $"job canceled");
            }
            else
            {
                SafeScan(MonitorEvents.ExecutionTimeout, context, cancellationToken);
                var timeout = TriggerHelper.GetTimeoutWithDefault(context.Trigger);
                MessageBroker.AppendLog(LogLevel.Error, $"timeout occur, cancel the job running (timeout value: {FormatTimeSpan(timeout)})");
            }

            throw;
        }
    }

    protected async Task InitializePersistTimer(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        if (AppSettings.General.PersistRunningJobsSpan == null) { AppSettings.General.PersistRunningJobsSpan = Consts.PersistRunningJobsSpanDefaultValue; }
        if (AppSettings.General.PersistRunningJobsSpan.Value.TotalMinutes < 1) { return; }

        var fid = context.FireInstanceId ?? Consts.Undefined;
        _persistTimer = new PeriodicTimer(AppSettings.General.PersistRunningJobsSpan.Value);

        try
        {
            while (await _persistTimer.WaitForNextTickAsync(cancellationToken))
            {
                try
                {
                    var log = LogQueueFactory.Instance.GetLogText(fid);
                    var exText = LogQueueFactory.Instance.GetExceptionText(fid);
                    var duration = (int)context.JobRunTime.TotalMilliseconds;
                    await historyDal.PersistJobInstanceData(fid, log, exText, duration, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var source = nameof(InitializePersistTimer);
                    logger.LogError(ex, errorMessage, source, context.JobDetail.Key.Group, context.JobDetail.Key.Name);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var source = nameof(InitializePersistTimer);
            logger.LogError(ex, errorMessage, source, context.JobDetail.Key.Group, context.JobDetail.Key.Name);
        }
    }

    private static void DoNothingMethod()
    {
        //// *** Do Nothing Method *** ////
    }

    private static string FormatTimeSpan(TimeSpan timeSpan)
    {
        if (timeSpan.TotalSeconds < 1) { return $"{timeSpan.TotalMilliseconds:N0}ms"; }
        if (timeSpan.TotalDays >= 1) { return $"{timeSpan:\\(d\\)\\ hh\\:mm\\:ss}"; }
        return $"{timeSpan:hh\\:mm\\:ss}";
    }
}

public abstract class BaseCommonJob<TProperties>(
    ILogger logger,
    IJobPropertyDataLayer dataLayer,
    IJobHistoryPersistenceDataLayer historyDal,
    JobMonitorUtil jobMonitorUtil,
    IClusterUtil clusterUtil) : BaseCommonJob(jobMonitorUtil, historyDal, logger), IJob
where TProperties : class, IJobProperties, new()
{
    protected readonly ILogger _logger = logger;
    public string FireInstanceId { get; private set; } = string.Empty;
    public TProperties Properties { get; private set; } = new();
    protected CancellationToken ExecutionCancellationToken => _executionTokenSource?.Token ?? default;

    public abstract ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default);

    protected static string? ValidateConnectionName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) { return null; }

        var settingsKey = Global.GlobalConfig.Keys
            .FirstOrDefault(k =>
                string.Equals(k, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(k, $"ConnectionStrings:{name}", StringComparison.OrdinalIgnoreCase))
            ?? throw new PlanarException($"connection string name '{name}' could not be found in global config");

        var value = Global.GlobalConfig[settingsKey];
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new PlanarException($"connection string name '{name}' in global config has null or empty value");
        }

        return value;
    }

    protected async Task<IReadOnlyDictionary<string, string>> ValidateResources(IResourceJobProperties properties, Lazy<IJobResourceDataLayer> dal)
    {
        if (properties.ResourceNames == null || !properties.ResourceNames.Any()) { return new Dictionary<string, string>(); }

        var resources = new Dictionary<string, string>(
            await dal.Value.GetResources(properties.ResourceNames, ExecutionCancellationToken),
            StringComparer.OrdinalIgnoreCase);
        var missing = properties.ResourceNames.Except(resources.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count == 0) { return resources; }

        var message = $"job '{GetType().FullName}' has missing resources: {string.Join(", ", missing)}";
        throw new PlanarException(message);
    }

    protected async Task FinalizeJob(IJobExecutionContext context)
    {
        try
        {
            StopMonitorDuration();
        }
        catch (Exception ex)
        {
            var source = nameof(FinalizeJob);
            _logger.LogError(ex, errorMessage, source, context.JobDetail.Key.Group, context.JobDetail.Key.Name);
        }

        JobExecutionMetadata? metadata = null;
        try
        {
            metadata = JobExecutionMetadata.GetInstance(context);
            MessageBroker.Context.ReportProgress(100);
        }
        catch (Exception ex)
        {
            var source = nameof(FinalizeJob);
            _logger.LogError(ex, errorMessage, source, context.JobDetail.Key.Group, context.JobDetail.Key.Name);
        }

        try
        {
            _persistTimer?.Dispose();
        }
        catch (Exception ex)
        {
            var source = nameof(FinalizeJob);
            _logger.LogError(ex, errorMessage, source, context.JobDetail.Key.Group, context.JobDetail.Key.Name);
        }

        await SafeHandleSequence(context, metadata);
    }

    protected async Task Initialize(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        await SetPropertiesAndGlobalConfig(context);

        FireInstanceId = context.FireInstanceId;

        string? path = null;
        if (Properties is IFileJobProperties pathProperties)
        {
            path = pathProperties.Path;
        }

        var settings = LoadJobSettings(path);
        SetSettings(settings);

        var broker = new JobLogBroker(context, Settings, MonitorUtil);
        SetMessageBroker(broker);

        cancellationToken.Register(() =>
        {
            MessageBroker.AppendLog(LogLevel.Error, "job get a request for cancel running");
        });

        _executionTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var timeout = TriggerHelper.GetTimeoutWithDefault(context.Trigger);
        _executionTokenSource.CancelAfter(timeout);

        _ = InitializePersistTimer(context, _executionTokenSource.Token);

        SafeLogSequence(context);
    }

    protected IDictionary<string, string?> LoadJobSettings(string? path)
    {
        try
        {
            var jobSettings = JobSettingsLoader.LoadJobSettings(path, Global.GlobalConfig, _globalConfigKeys);
            return jobSettings;
        }
        catch (Exception ex)
        {
            var source = nameof(LoadJobSettings);
            _logger.LogError(ex, "fail at {Source}", source);
            throw new CommonJobException($"fail at {source}", ex);
        }
    }

    protected void ValidateMandatoryString(string? value, string propertyName)
    {
        if (!string.IsNullOrEmpty(value)) { value = value.Trim(); }
        if (string.IsNullOrEmpty(value))
        {
            throw new PlanarException($"property {propertyName} is mandatory for job '{GetType().FullName}'");
        }
    }

    protected private async Task SafeHandleSequence(IJobExecutionContext context, JobExecutionMetadata? metadata)
    {
        if (metadata == null) { return; }

        try
        {
            var sequenceInstanceId = JobHelper.GetSequenceInstanceId(context.MergedJobDataMap);
            if (string.IsNullOrWhiteSpace(sequenceInstanceId)) { return; }

            var exception = metadata.UnhandledException;

            if (exception == null)
            {
                await SignalSequenceEvent(context, sequenceInstanceId, SequenceJobStepEvent.Success);
            }
            else
            {
                await SignalSequenceEvent(context, sequenceInstanceId, SequenceJobStepEvent.Fail);
            }
        }
        catch (Exception ex)
        {
            var source = nameof(SafeHandleSequence);
            _logger.LogError(ex, errorMessage, source, context.JobDetail.Key.Group, context.JobDetail.Key.Name);
        }
    }

    private async Task SignalSequenceEvent(IJobExecutionContext context, string sequenceInstanceId, SequenceJobStepEvent @event)
    {
        var success = await SequenceManager.SignalEvent(context.JobDetail.Key, context.FireInstanceId, sequenceInstanceId, @event);
        if (success) { return; }

        if (AppSettings.Cluster.Clustering)
        {
            await clusterUtil.SequenceSignalEvent(context.JobDetail.Key, context.FireInstanceId, sequenceInstanceId, (int)@event);
        }
    }

    private void SafeLogSequence(IJobExecutionContext context)
    {
        try
        {
            var instanceId = JobHelper.GetSequenceInstanceId(context.MergedJobDataMap);
            if (string.IsNullOrWhiteSpace(instanceId)) { return; }

            var triggerId = JobHelper.GetSequenceTriggerId(context.MergedJobDataMap);
            var jobKey = JobHelper.GetSequenceJobKey(context.MergedJobDataMap);
            MessageBroker.AppendLog(LogLevel.Information, Separator);
            MessageBroker.AppendLog(LogLevel.Information, $"job was triggered by sequence");
            MessageBroker.AppendLog(LogLevel.Information, Separator);
            MessageBroker.AppendLog(LogLevel.Information, $" key: {jobKey}");
            MessageBroker.AppendLog(LogLevel.Information, $" trigger: {triggerId}");
            MessageBroker.AppendLog(LogLevel.Information, $" fire instance id: {instanceId}");
            MessageBroker.AppendLog(LogLevel.Information, Separator);
        }
        catch (Exception ex)
        {
            var source = nameof(SafeLogSequence);
            _logger.LogError(ex, errorMessage, source, context.JobDetail.Key.Group, context.JobDetail.Key.Name);
        }
    }

    private async Task SetPropertiesAndGlobalConfig(IJobExecutionContext context)
    {
        var jobId = JobHelper.GetJobId(context.JobDetail);
        if (jobId == null)
        {
            var title = JobHelper.GetKeyTitle(context.JobDetail);
            throw new PlanarException($"fail to get job id while execute job {title}");
        }

        var p = await dataLayer.GetJobProperty(jobId);
        if (string.IsNullOrEmpty(p.Properties))
        {
            var title = JobHelper.GetKeyTitle(context.JobDetail);
            throw new PlanarException($"fail to get job properties while execute job {title} (id: {jobId})");
        }

        Properties = YmlUtil.Deserialize<TProperties>(p.Properties);
        Properties.FillGlobalConfigPlaceholder(Global.GlobalConfig); // set yml place holders

        // Only planar job filters global config keys, other jobs will use all global config
        if (p.GlobalConfigKeys == null || Properties is not IPlanarJobProperties)
        {
            _globalConfigKeys = null;
        }
        else if (string.IsNullOrWhiteSpace(p.GlobalConfigKeys))
        {
            _globalConfigKeys = [];
        }
        else
        {
            _globalConfigKeys = YmlUtil.Deserialize<IEnumerable<string>>(p.GlobalConfigKeys);
        }
    }
}