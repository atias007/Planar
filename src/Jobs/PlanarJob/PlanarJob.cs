using CloudNative.CloudEvents;
using CommonJob;
using CommonJob.MessageBrokerEntities;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Planar.API.Common.Entities;
using Planar.Common;
using Planar.Common.Exceptions;
using Planar.Common.Helpers;
using Planar.Service.General;
using PlanarJob;
using PlanarJobInner;
using Quartz;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mime;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Planar;

public abstract class PlanarJob(
    ILogger logger,
    IJobPropertyDataLayer dataLayer,
    IJobHistoryPersistenceDataLayer historyDal,
    JobMonitorUtil jobMonitorUtil,
    IClusterUtil clusterUtil,
    IServiceProvider serviceProvider) : BaseProcessJob<PlanarJobProperties>(logger, dataLayer, historyDal, jobMonitorUtil, clusterUtil)
{
    private const int HealthCheckTimeoutSeconds = 30;
    private readonly Lock ConsoleLocker = new();
    private readonly bool _isDevelopment = AppSettings.General.IsDevelopment;
    private bool _isHealthCheck;
    private string? _contextFilename;
    private AutoResetEvent? _healthCheckResetEvent;
    private AutoResetEvent? _invokeResetEvent;
    private PlanarJobExecutionException? _executionException;
    private readonly List<PlanarJobException> _jobActionExceptions = [];

    public override async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            MqttBrokerService.RegisterInterceptingPublish(InterceptingPublishAsync, context.FireInstanceId);
            await Initialize(context, cancellationToken);
        }
        catch (Exception ex)
        {
            HandleException(context, ex);
            await FinalizeJob(context);
            UnregisterMqttBrokerService(context.FireInstanceId);
            return;
        }

        if (Properties.Process != null)
        {
            await SafeExecuteProcess(context, ExecutionCancellationToken);
        }
        else if (Properties.RabbitMq != null)
        {
            await SafeExecuteRabbitMq(context, ExecutionCancellationToken);
        }
        else if (Properties.Http != null)
        {
            await SafeExecuteHttp(context, ExecutionCancellationToken);
        }
        else
        {
            _logger.LogError("planar job with invoke type '{InvokeType}' is not supported or has no properties (job key: {JobKey})", Properties.InvokeMethod, context.JobDetail.Key);
            MessageBroker.AppendLog(LogLevel.Error, $"planar job with invoke type '{Properties.InvokeMethod}' is not supported or has no properties (job key: {context.JobDetail.Key})");
        }
    }

    private async Task SafeExecuteHttp(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            ValidateHttpJob();
            SafeLogInvokeJobDetails(context);
            cancellationToken.Register(async () => await OnHttpCancel(context, cancellationToken));
            _ = SafeStartMonitorDuration(context, ExecutionCancellationToken);
            await InvokeHttpJob(context, ExecutionCancellationToken);
            StopMonitorDuration();
            ValidateHealthCheck();
            CheckJobError();
        }
        catch (Exception ex)
        {
            HandleException(context, ex);
        }
        finally
        {
            await FinalizeJob(context);
            UnregisterMqttBrokerService(context.FireInstanceId);
        }
    }

    private async Task SafeExecuteRabbitMq(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            ValidateRabbitMqJob();
            SafeLogInvokeJobDetails(context);
            cancellationToken.Register(async () => await OnRabbitMqCancel(context));
            _ = SafeStartMonitorDuration(context, cancellationToken);
            await InvokeRabbitMqJob(context);
            StopMonitorDuration();
            ValidateHealthCheck();
            CheckJobError();
        }
        catch (Exception ex)
        {
            HandleException(context, ex);
        }
        finally
        {
            await FinalizeJob(context);
            UnregisterMqttBrokerService(context.FireInstanceId);
        }
    }

    private async Task SafeExecuteProcess(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            ValidateProcessJob();
            ValidateExeFile();
            SafeLogInvokeJobDetails(context);
            cancellationToken.Register(OnProcessCancel);
            var timeout = TriggerHelper.GetTimeoutWithDefault(context.Trigger);
            var startInfo = await GetProcessStartInfo();
            _ = SafeStartMonitorDuration(context, ExecutionCancellationToken);
            var success = StartProcess(startInfo, timeout);
            StopMonitorDuration();
            if (!success)
            {
                OnTimeout(context, ExecutionCancellationToken);
            }

            ValidateExitCode();
            ValidateHealthCheck();
            LogProcessInformation();
            CheckProcessCancel();
            CheckJobError();
        }
        catch (Exception ex)
        {
            HandleException(context, ex);
        }
        finally
        {
            await FinalizeJob(context);
            FinalizeProcess();
            UnregisterMqttBrokerService(context.FireInstanceId);
            SafeDeleteContextFile();
        }
    }

    private async Task OnHttpCancel(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(Properties.Http);
        ArgumentException.ThrowIfNullOrWhiteSpace(Properties.Http.BaseUrl);

        using var httpClient = new HttpClient();
        httpClient.BaseAddress = new Uri(Properties.Http.BaseUrl);
        var resource = $"planar/invoke/{Properties.Http.Route}";
        var request = new HttpRequestMessage(HttpMethod.Post, resource)
        {
            Content = new StringContent(string.Empty, Encoding.UTF8, MediaTypeNames.Application.Json),
            Headers =
            {
                { "FireInstanceId", context.FireInstanceId },
                { "Command", "Cancel" }
            }
        };

        for (int i = 0; i < 20; i++)
        {
            var response = await httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound) { continue; }
            response.EnsureSuccessStatusCode();
        }
    }

    private async Task OnRabbitMqCancel(IJobExecutionContext context)
    {
        if (Properties.RabbitMq == null) { return; }
        var factory = serviceProvider.GetRequiredService<RabbitMqFactory>();
        var exchange = Properties.RabbitMq.Exchange;
        var routingKey = Properties.RabbitMq.RoutingKey;
        await factory.PublishAsync(
            exchange,
            routingKey,
            context.FireInstanceId,
            command: "Cancel",
            encryptPayload: false,
            body: string.Empty,
            copies: 20);
    }

    private async Task InvokeHttpJob(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(Properties.Http);
        ArgumentException.ThrowIfNullOrWhiteSpace(Properties.Http.BaseUrl);

        var key = AppSettings.General.EncryptionKeyBytes;
        var encryptPayload = Properties.EncryptPayload && key != null && key.Length == 32;

        HttpContent content;
        if (encryptPayload)
        {
            ArgumentNullException.ThrowIfNull(key);
            var encrypted = AesGcmStringCipher.Encrypt(MessageBroker.Details, key);
            content = new StringContent(encrypted, Encoding.UTF8, MediaTypeNames.Text.Plain);
        }
        else
        {
            content = new StringContent(MessageBroker.Details, Encoding.UTF8, MediaTypeNames.Application.Json);
        }

        using var httpClient = new HttpClient();
        httpClient.BaseAddress = new Uri(Properties.Http.BaseUrl);
        var resource = $"planar/invoke/{Properties.Http.Route}";
        var request = new HttpRequestMessage(HttpMethod.Post, resource)
        {
            Content = content,
            Headers =
            {
                { "FireInstanceId", context.FireInstanceId },
                { "Command", "Invoke" },
                { "Encrypted", encryptPayload.ToString() }
            }
        };

        var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        _healthCheckResetEvent = new AutoResetEvent(false);
        var success = _healthCheckResetEvent.WaitOne(HealthCheckTimeoutSeconds * 1_000);
        if (!success) { return; }

        _invokeResetEvent = new AutoResetEvent(false);
        var timeout = TriggerHelper.GetTimeoutWithDefault(context.Trigger);
        success = _invokeResetEvent.WaitOne(timeout);
        if (!success)
        {
            await OnHttpCancel(context, cancellationToken);
            MessageBroker.AppendLog(LogLevel.Error, $"http job invoke timeout expire. timeout was {timeout:hh\\:mm\\:ss}");
        }
    }

    private async Task InvokeRabbitMqJob(IJobExecutionContext context)
    {
        if (Properties.RabbitMq == null) { return; }

        var factory = serviceProvider.GetRequiredService<RabbitMqFactory>();
        var exchange = Properties.RabbitMq.Exchange;
        var routingKey = Properties.RabbitMq.RoutingKey;
        await factory.PublishAsync(
            exchange,
            routingKey,
            context.FireInstanceId,
            command: "Invoke",
            encryptPayload: Properties.EncryptPayload,
            body: MessageBroker.Details,
            timeoutSeconds: HealthCheckTimeoutSeconds);

        _healthCheckResetEvent = new AutoResetEvent(false);
        var success = _healthCheckResetEvent.WaitOne(HealthCheckTimeoutSeconds * 1_000);
        if (!success) { return; }

        _invokeResetEvent = new AutoResetEvent(false);
        var timeout = TriggerHelper.GetTimeoutWithDefault(context.Trigger);
        success = _invokeResetEvent.WaitOne(timeout);
        if (!success)
        {
            await OnRabbitMqCancel(context);
            MessageBroker.AppendLog(LogLevel.Error, $"RabbitMQ job invoke timeout expire. timeout was {timeout:hh\\:mm\\:ss}");
        }
    }

    private void SafeLogInvokeJobDetails(IJobExecutionContext context)
    {
        try
        {
            if (context.MergedJobDataMap.TryGetValue(Consts.InvokeJobJobIdDataKey, out var jobIdObj) &&
                context.MergedJobDataMap.TryGetValue(Consts.InvokeJobInstanceIdDataKey, out var instanceIdObj))
            {
                var jobId = jobIdObj?.ToString() ?? "[no job id]";
                var instanceId = instanceIdObj?.ToString() ?? "[no instance id]";
                MessageBroker.AppendLog(LogLevel.Information, Separator);
                MessageBroker.AppendLog(LogLevel.Information, "job was invoked from another planar job");
                MessageBroker.AppendLog(LogLevel.Information, $"invoker job key: {jobId}");
                MessageBroker.AppendLog(LogLevel.Information, $"invoker instance id: {instanceId}");
                MessageBroker.AppendLog(LogLevel.Information, Separator);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "fail to log invoke job details at {Method}", nameof(SafeLogInvokeJobDetails));
        }
    }

    private void SafeDeleteContextFile()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_contextFilename) && File.Exists(_contextFilename))
            {
                SafeDeleteFile(_contextFilename);
            }
        }
        catch
        {
            // *** DO NOTHING ***
        }

        try
        {
            var path = Path.Combine(FileProperties.Path, Consts.PlanarJobArgumentContextFolder);
            var files = Directory.GetFiles(path, "*.ctx").Select(f => new FileInfo(f));
            foreach (var file in files)
            {
                if (file.LastWriteTime < DateTimeOffset.Now.AddDays(-1))
                {
                    SafeDeleteFile(file);
                }
            }
        }
        catch
        {
            // *** DO NOTHING ***
        }
    }

    private static void SafeDeleteFile(string filename)
    {
        try
        {
            File.Delete(filename);
        }
        catch
        {
            // *** DO NOTHING ***
        }
    }

    private static void SafeDeleteFile(FileInfo file)
    {
        try
        {
            file.Delete();
        }
        catch
        {
            // *** DO NOTHING ***
        }
    }

    private void CheckJobError()
    {
        if (_executionException == null)
        {
            if (_jobActionExceptions.Count == 0) { return; }
            if (_jobActionExceptions.Count == 1) { throw _jobActionExceptions[0]; }
            if (_jobActionExceptions.Count > 1) { throw new AggregateException("there are multiple job invoke errors", _jobActionExceptions); }
        }
        else
        {
            if (_jobActionExceptions.Count == 0) { throw _executionException; }

            var list = new List<Exception> { _executionException };
            list.AddRange(_jobActionExceptions);
            throw new AggregateException("there are multiple errors", list);
        }
    }

    private void ValidateExeFile()
    {
        if (!FileExtensionIsExe(Filename))
        {
            _logger.LogError("process filename '{Filename}' must have 'exe' extension", Filename);
            MessageBroker.AppendLog(LogLevel.Error, $"process filename '{Filename}' must have 'exe' extension");
            throw new PlanarException($"process filename '{Filename}' must have 'exe' extension");
        }
    }

    private void ValidateHttpJob()
    {
        if (string.IsNullOrWhiteSpace(Properties.Http?.BaseUrl))
        {
            const string message = "planar job with http invoke method must have url";
            _logger.LogError(message);
            MessageBroker.AppendLog(LogLevel.Error, message);
            throw new PlanarException(message);
        }

        if (!Uri.TryCreate(Properties.Http?.BaseUrl, UriKind.Absolute, out _))
        {
            const string message = "planar job with http invoke method must have valid url ('{Url}' is invalid)";
            _logger.LogError(message, Properties.Http?.BaseUrl);
            MessageBroker.AppendLog(LogLevel.Error, message);
            throw new PlanarException(message);
        }

        if (string.IsNullOrWhiteSpace(Properties.Http?.Route))
        {
            const string message = "planar job with http invoke method must have route";
            _logger.LogError(message);
            MessageBroker.AppendLog(LogLevel.Error, message);
            throw new PlanarException(message);
        }
    }

    private void ValidateRabbitMqJob()
    {
        if (string.IsNullOrWhiteSpace(Properties.RabbitMq?.RoutingKey))
        {
            const string message = "planar job with RabbitMQ invoke method must have routing key";
            _logger.LogError(message);
            MessageBroker.AppendLog(LogLevel.Error, message);
            throw new PlanarException(message);
        }

        if (string.IsNullOrWhiteSpace(Properties.RabbitMq?.Exchange))
        {
            const string message = "planar job with RabbitMQ invoke method must have exchange";
            _logger.LogError(message);
            MessageBroker.AppendLog(LogLevel.Error, message);
            throw new PlanarException(message);
        }
    }

    private static bool FileExtensionIsExe(string filename)
    {
        const string exe = ".exe";
        var fi = new FileInfo(filename);
        return string.Equals(fi.Extension, exe);
    }

    private static byte GetCloudEventByteValue(CloudEvent cloudEvent)
    {
        var data = ValidateCloudEventData(cloudEvent.Data);

        if (byte.TryParse(data, out var value))
        {
            return value;
        }
        else
        {
            throw new PlanarJobException($"Message broker channels '{cloudEvent.Type}' has invalid byte value '{cloudEvent.Data}'");
        }
    }

    private static string GetCloudEventStringValue(CloudEvent cloudEvent)
    {
        var data = ValidateCloudEventData(cloudEvent.Data);
        return data;
    }

    private static T GetCloudEventEntityValue<T>(CloudEvent cloudEvent)
        where T : class, new()
    {
        var data = ValidateCloudEventData(cloudEvent.Data);
        var log = JsonConvert.DeserializeObject<T>(data);
        return log
            ?? throw new PlanarJobException($"Message broker channels '{cloudEvent.Type}' has invalid '{typeof(T).Name}' value '{data}'");
    }

    private static int GetCloudEventInt32Value(CloudEvent cloudEvent)
    {
        var data = ValidateCloudEventData(cloudEvent.Data);

        if (int.TryParse(data, out var value))
        {
            return value;
        }
        else
        {
            throw new PlanarJobException($"Message broker channels '{cloudEvent.Type}' has invalid integer value '{cloudEvent.Data}'");
        }
    }

    private static string ValidateCloudEventData(object? data)
    {
        if (data == null)
        {
            throw new PlanarJobException("message broker has empty data");
        }

        var result = data.ToString();
        if (string.IsNullOrWhiteSpace(result))
        {
            throw new PlanarJobException("message broker has empty data");
        }

        return result;
    }

    private void CheckProcessCancel()
    {
        if (_processKilled)
        {
            throw new PlanarJobException($"process '{Filename}' was stopped at {DateTimeOffset.Now}");
        }
    }

    private void ValidateExitCode()
    {
        if (_process == null) { return; }
        if (!_process.HasExited) { return; }
        if (_process.ExitCode == 0) { return; }
        if (_processKilled) { return; }

        if (FinalOutputText.Length > 0)
        {
            MessageBroker.AppendLogRaw(FinalOutputText.ToString());
        }

        throw new PlanarJobException($"WARNING! Abnormal process exit code {_process.ExitCode}. this may cause by un-waited tasks\\threads");
    }

    private void ValidateHealthCheck()
    {
        try
        {
            if (HasHealthCheckSignal()) { return; }

            if (FinalOutputText.Length > 0)
            {
                var outputText = FinalOutputText.ToString();
                MessageBroker.AppendLogRaw(outputText);
                if (outputText.Contains(nameof(PlanarJobException)))
                {
                    throw new PlanarJobException("fail to execute job");
                }
            }

            var log = new LogEntity
            {
                Level = LogLevel.Warning,
                Message = "WARNING! No health check signal from job. Check if the following code: \"PlanarJob.StartAsync;\" exists in startup of your console project (Program.cs)"
            };

            MessageBroker.AppendLog(log);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "fail to handle health check at {Method}", nameof(FinalizeProcess));
        }

        throw new PlanarJobException("no health check signal from job. See job log for more information");
    }

    private static void UnregisterMqttBrokerService(string fireInstanceId)
    {
        MqttBrokerService.UnRegisterInterceptingPublish(fireInstanceId);
    }

    protected override async Task<ProcessStartInfo> GetProcessStartInfo()
    {
        var startInfo = await base.GetProcessStartInfo();
        var (base64String, isEncrypted, fileIdentifier) = await GetContextArgument(MessageBroker.Details);
        var hasFileIdentifier = !string.IsNullOrWhiteSpace(fileIdentifier);
        var arg1 = isEncrypted ? " --encrypted" : string.Empty;
        var arg2 = hasFileIdentifier ? $" --file-identifier {fileIdentifier}" : string.Empty;
        var arg3 = hasFileIdentifier ? string.Empty : $" --context {base64String}";
        startInfo.Arguments = $"--planar-service-mode{arg1}{arg2}{arg3}";
        startInfo.StandardErrorEncoding = Encoding.UTF8;
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        SetProcessToLinuxOs(startInfo);
        return startInfo;
    }

    private async Task<(string Base64String, bool IsEncrypted, string? FileIdentifier)> GetContextArgument(string details)
    {
        const int lengthLimit = 30_000;

        var key = AppSettings.General.EncryptionKeyBytes;
        var encryptPayload = Properties.EncryptPayload && key != null && key.Length == 32;
        string base64String;

        if (encryptPayload)
        {
            ArgumentNullException.ThrowIfNull(key);
            base64String = AesGcmStringCipher.Encrypt(details, key);
        }
        else
        {
            var bytes = Encoding.UTF8.GetBytes(details);
            base64String = Convert.ToBase64String(bytes);
        }

        if (base64String.Length <= lengthLimit) { return (base64String, encryptPayload, null); }

        try
        {
            var path = Path.Combine(FileProperties.Path, Consts.PlanarJobArgumentContextFolder);
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }

            var identifier = Guid.NewGuid().ToString("N");
            var filename = Path.Combine(path, $"{identifier}.ctx");
            await File.WriteAllTextAsync(filename, base64String);
            _contextFilename = filename;
            var bytes = Encoding.UTF8.GetBytes(identifier);
            return (Convert.ToBase64String(bytes), encryptPayload, identifier);
        }
        catch (Exception ex)
        {
            throw new PlanarJobException("fail to create temporary argument context file", ex);
        }
    }

    private static void SetProcessToLinuxOs(ProcessStartInfo startInfo)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            var filename = GetFilenameFoLinux(startInfo.FileName);
#pragma warning disable S4036 // OS commands should not rely on PATH resolution
            startInfo.FileName = "dotnet";
#pragma warning restore S4036 // OS commands should not rely on PATH resolution
            startInfo.Arguments = $"\"{filename}\" {startInfo.Arguments}";
        }
    }

    private static string GetFilenameFoLinux(string filename)
    {
        var fi = new FileInfo(filename);
        if (string.Equals(fi.Extension, ".exe", StringComparison.OrdinalIgnoreCase))
        {
            var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(filename);
            var newFileName = $"{fileNameWithoutExtension}.dll";
            return newFileName;
        }
        else
        {
            return filename;
        }
    }

    private void InterceptingPublishAsync(CloudEventArgs e)
    {
        try
        {
            InterceptingPublishAsyncInner(e);
        }
        catch (PlanarJobException ex)
        {
            _logger.LogCritical(ex, "fail intercepting published message on MQTT broker event. {Error}", ex.Message);
        }
        catch (JobMonitorException ex)
        {
            _logger.LogError(ex, "fail to execute monitor event");
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "fail intercepting published message on MQTT broker event");
        }
    }

    private void WriteToConsole(LogEntity logEntity)
    {
        if (_isDevelopment)
        {
            lock (ConsoleLocker)
            {
                SetLogLineColor(logEntity);
                Console.WriteLine($" » {logEntity.Message}");
                Console.ResetColor();
            }
        }
    }

    private static void SetLogLineColor(LogEntity logEntity)
    {
        Console.ForegroundColor = logEntity.Level switch
        {
            LogLevel.Warning => ConsoleColor.DarkYellow,
            LogLevel.Error => ConsoleColor.Red,
            LogLevel.Debug => ConsoleColor.DarkCyan,
            LogLevel.Trace => ConsoleColor.DarkGreen,
            LogLevel.Critical => ConsoleColor.Magenta,
            _ => ConsoleColor.White,
        };
    }

    protected void SafeScan(MonitorCustomEventInfo customEventInfo, IJobExecutionContext context, CancellationToken cancellationToken)
    {
        try
        {
            var name = $"{nameof(MonitorEvents.CustomEvent1)[..^1]}{customEventInfo.Number}";
            if (!MonitorEventsParser.TryParse(name, out var @event))
            {
                _logger.LogError("monitor event '{Name}' is not valid", name);
                return;
            }

            var exception = new PlanarJobCustomMonitorException(customEventInfo.Message ?? "[no message]");
            MonitorUtil.Scan(@event, context, exception, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            var source = nameof(SafeScan);
            _logger.LogCritical(ex, "Error handle {Source}: {Message}", source, ex.Message);
        }
    }

    private void InterceptingPublishAsyncInner(CloudEventArgs e)
    {
        SetHealthCheckSignal();

        if (!Enum.TryParse<MessageBrokerChannels>(e.CloudEvent.Type, ignoreCase: true, out var channel))
        {
            _logger.LogError("message broker channels '{Type}' is not valid", e.CloudEvent.Type);
            return;
        }

        int iValue;
        KeyValueObject kv;
        switch (channel)
        {
            case MessageBrokerChannels.AddAggregateException:
                var ex = GetCloudEventEntityValue<ExceptionDto>(e.CloudEvent);
                MessageBroker.AddAggregateException(ex);
                break;

            case MessageBrokerChannels.AppendLog:
                var log = GetCloudEventEntityValue<LogEntity>(e.CloudEvent);
                MessageBroker.AppendLog(log);
                WriteToConsole(log);
                break;

            case MessageBrokerChannels.IncreaseEffectedRows:
                iValue = GetCloudEventInt32Value(e.CloudEvent);
                MessageBroker.IncreaseEffectedRows(iValue);
                break;

            case MessageBrokerChannels.SetEffectedRows:
                iValue = GetCloudEventInt32Value(e.CloudEvent);
                MessageBroker.SetEffectedRows(iValue);
                break;

            case MessageBrokerChannels.PutJobData:
                kv = GetCloudEventEntityValue<KeyValueObject>(e.CloudEvent);
                MessageBroker.PutJobDataAction(kv);
                break;

            case MessageBrokerChannels.RemoveJobData:
                kv = GetCloudEventEntityValue<KeyValueObject>(e.CloudEvent);
                MessageBroker.RemoveJobDataAction(kv);
                break;

            case MessageBrokerChannels.PutTriggerData:
                kv = GetCloudEventEntityValue<KeyValueObject>(e.CloudEvent);
                MessageBroker.PutTriggerDataAction(kv);
                break;

            case MessageBrokerChannels.RemoveTriggerData:
                kv = GetCloudEventEntityValue<KeyValueObject>(e.CloudEvent);
                MessageBroker.RemoveTriggerDataAction(kv);
                break;

            case MessageBrokerChannels.ClearTriggerData:
                MessageBroker.ClearTriggerDataAction();
                break;

            case MessageBrokerChannels.ClearJobData:
                MessageBroker.ClearJobDataAction();
                break;

            case MessageBrokerChannels.UpdateProgress:
                var progress = GetCloudEventByteValue(e.CloudEvent);
                MessageBroker.UpdateProgress(progress, ExecutionCancellationToken);
                break;

            case MessageBrokerChannels.ReportException:
                var value = GetCloudEventStringValue(e.CloudEvent);
                _executionException = new PlanarJobExecutionException(value);
                break;

            case MessageBrokerChannels.ReportExceptionV2:
                var exValue = GetCloudEventEntityValue<PlanarJobExecutionExceptionDto>(e.CloudEvent);
                _executionException = new PlanarJobExecutionException(exValue.Message ?? "[no message]")
                {
                    ExceptionText = exValue.ExceptionText,
                    MostInnerMessage = exValue.MostInnerMessage,
                    MostInnerExceptionText = exValue.MostInnerExceptionText
                };
                break;

            case MessageBrokerChannels.HealthCheck:
                // *** DO NOTHING *** //
                break;

            case MessageBrokerChannels.MonitorCustomEvent:
                var monitorValue = GetCloudEventEntityValue<MonitorCustomEventInfo>(e.CloudEvent);
                SafeScan(monitorValue, MessageBroker.Context, ExecutionCancellationToken);
                break;

            case MessageBrokerChannels.InvokeJob:
                var invokeValue = GetCloudEventEntityValue<InvokeJobModel>(e.CloudEvent);
                RunInvokeJob(invokeValue).Wait();
                break;

            case MessageBrokerChannels.QueueInvokeJob:
                var queueInvokeValue = GetCloudEventEntityValue<QueueInvokeJobModel>(e.CloudEvent);
                RunQueueInvokeJob(queueInvokeValue).Wait();
                break;

            case MessageBrokerChannels.FinishInvokeJob:
                _invokeResetEvent?.Set();
                break;

            default:
                _logger.LogWarning("PlanarJob intercepting published message with unsupported channel {Channel}", channel);
                break;
        }
    }

    private void SetHealthCheckSignal()
    {
        if (!_isHealthCheck)
        {
            var metadata = JobExecutionMetadata.GetInstance(MessageBroker.Context);
            metadata.SetHealthCheck();
        }

        _isHealthCheck = true;
        _healthCheckResetEvent?.Set();
        SafeUnsubscribeOutput();
    }

    private bool HasHealthCheckSignal()
    {
        if (_isHealthCheck) { return true; }

        var metadata = JobExecutionMetadata.GetInstance(MessageBroker.Context);
        return metadata.HealthCheck;
    }

    private async Task RunInvokeJob(InvokeJobModel invokeJob)
    {
        var request = new QueueInvokeJobRequest
        {
            Id = invokeJob.Id,
            Data = invokeJob.Options?.Data,
            NowOverrideValue = invokeJob.Options?.NowOverrideValue,
            Timeout = invokeJob.Options?.Timeout,
            DueDate = DateTime.Now.AddSeconds(3), // Default due date for invoke job is 3 seconds from now
            MaxRetries = invokeJob.Options?.MaxRetries,
            RetrySpan = invokeJob.Options?.RetrySpan
        };

        await RunQueueInvokeJob(request);
    }

    private async Task RunQueueInvokeJob(QueueInvokeJobModel invokeJob)
    {
        var request = new QueueInvokeJobRequest
        {
            Id = invokeJob.Id,
            Data = invokeJob.Options?.Data,
            NowOverrideValue = invokeJob.Options?.NowOverrideValue,
            Timeout = invokeJob.Options?.Timeout,
            DueDate = invokeJob.DueDate,
            MaxRetries = invokeJob.Options?.MaxRetries,
            RetrySpan = invokeJob.Options?.RetrySpan
        };

        await RunQueueInvokeJob(request);
    }

    private async Task RunQueueInvokeJob(QueueInvokeJobRequest request)
    {
        var validator = serviceProvider.GetRequiredService<IValidator<QueueInvokeJobRequest>>();
        var jobActions = serviceProvider.GetRequiredService<IJobActions>();

        var validationResult = validator.Validate(request);
        if (!validationResult.IsValid)
        {
            var errorMessage = string.Join(", ", validationResult.Errors.Select(e => e.ErrorMessage));
            Log(LogLevel.Error, $"validation failed for job invoke. job id: {request.Id}. error: {errorMessage}");
            _jobActionExceptions.Add(new PlanarJobException($"validation failed for job invoke. job id {request.Id}"));
            return;
        }

        try
        {
            var jobKey = await jobActions.InternalJobPrepareQueueInvoke(request);
            request.Data ??= [];
            request.Data.TryAdd(Consts.InvokeJobJobIdDataKey, MessageBroker.Context.JobDetail.Key.ToString());
            request.Data.TryAdd(Consts.InvokeJobInstanceIdDataKey, MessageBroker.Context.FireInstanceId);

            var trigger = await jobActions.InternalJobQueueInvoke(request, jobKey);
            Log(LogLevel.Information, $"job invoke queued successfully. job id: {request.Id}. trigger id: {trigger.Id}");
        }
        catch (Exception ex)
        {
            Log(LogLevel.Error, $"job invoke failed for. job id {request.Id}. error: {ex.Message}");
            _jobActionExceptions.Add(new PlanarJobException($"job invoke failed for. job id: {request.Id}. error: {ex.Message}"));
        }
    }

    private void Log(LogLevel level, string message)
    {
        var logEntity = new LogEntity(level, message);
        MessageBroker.AppendLog(logEntity);
        WriteToConsole(logEntity);
    }
}