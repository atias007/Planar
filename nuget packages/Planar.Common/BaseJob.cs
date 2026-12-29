using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Protocol;
using Planar.Common;
using Planar.Job.Attributes;
using Planar.Job.Logger;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Timer = System.Timers.Timer;

namespace Planar.Job
{
    public abstract partial class BaseJob : IBaseJob
    {
        private BaseJobFactory _baseJobFactory = null!;
        private IConfiguration _configuration = null!;
        private ILogger _logger = null!;
        private IServiceProvider _provider = null!;
        private Timer? _timeoutTimer;
        private Version? _version;
        private AutoResetEvent? _executeResetEvent;
        private IHostedJobProperties? _hostedProperties;
        private CancellationTokenSource? _timeoutCancelTokenSource;
        private CancellationTokenSource? _linkedCancelTokenSource;

        private CancellationToken JobCancelToken => _linkedCancelTokenSource?.Token ?? CancellationToken.None;

        private bool _isHosted = false;
        private JobExecutionContext _context = new JobExecutionContext();
        private bool _inConfiguration;

        public int? EffectedRows => _baseJobFactory.EffectedRows;

        public int ExceptionCount => _baseJobFactory.ExceptionCount;

        public TimeSpan JobRunTime => _baseJobFactory.JobRunTime;

        protected ILogger Logger
        {
            get
            {
                return _logger;
            }
            private set
            {
                _logger = value;
            }
        }

        protected IServiceProvider ServiceProvider => _provider;
        protected IConfiguration Configuration => _configuration;

        protected Version? Version
        {
            get { return _version; }
            set
            {
                if (!_inConfiguration)
                {
                    throw new PlanarJobException("Version can be set only in Configure method");
                }

                _version = value;
            }
        }

        public IJobExecutionContext Context => _context;

        public abstract void Configure(IConfigurationBuilder configurationBuilder, IJobExecutionContext context);

        public abstract ValueTask ExecuteJob(IJobExecutionContext context, CancellationToken cancellationToken = default);

        public abstract void RegisterServices(IConfiguration configuration, IServiceCollection services, IJobExecutionContext context);

#if NETSTANDARD2_0

        internal async Task<bool> Execute(string json, IHostedJobProperties hostedProperties, CancellationToken cancellationToken)
#else

        internal async Task<bool> Execute(string json, IHostedJobProperties? hostedProperties, CancellationToken cancellationToken)
#endif
        {
            _hostedProperties = hostedProperties;
            _isHosted = hostedProperties != null;
            Action<IConfigurationBuilder, IJobExecutionContext> configureAction = Configure;
            Action<IConfiguration, IServiceCollection, IJobExecutionContext> registerServicesAction = RegisterServices;

#if NETSTANDARD2_0
            Exception initializeException = null;
            try { InitializeBaseJobFactory(json); } catch (Exception ex) { initializeException = ex; }
            try { InitializeConfiguration(_context, configureAction); } catch (Exception ex) { if (initializeException == null) { initializeException = ex; } }
            try { InitializeDependencyInjection(_context, _baseJobFactory, registerServicesAction); } catch (Exception ex) { if (initializeException == null) { initializeException = ex; } }
#else
            Exception? initializeException = null;
            try { InitializeBaseJobFactory(json); } catch (Exception ex) { initializeException = ex; }
            try { InitializeConfiguration(_context, configureAction); } catch (Exception ex) { initializeException ??= ex; }
            try { InitializeDependencyInjection(_context, _baseJobFactory, registerServicesAction); } catch (Exception ex) { initializeException ??= ex; }
#endif

            await OpenMqttConnection();

            try
            {
                await SendHealthCheckSignal(1);
                _ = SendHealthCheckSignal(5);

                Logger = ServiceProvider.GetRequiredService<ILogger>();

                var mapper = new JobMapper(_logger);
                mapper.MapJobInstanceProperties(_context, this);
                LogVersion();

                if (initializeException != null) { throw initializeException; }

                var timeout = _context.TriggerDetails.Timeout;
                if (timeout == null || timeout.Value.TotalSeconds < 1) { timeout = TimeSpan.FromHours(2); }
                var ct = GetContextTimeoutCancellationToken(timeout.Value, cancellationToken);

                LogStartExecute();

                _baseJobFactory.StartTiming();
                await ExecuteJob(_context, ct);
                _timeoutTimer?.Stop();
                _baseJobFactory.StopTiming();

                LogEndExecute();

                return true;
            }
            catch (Exception ex)
            {
                await HandleException(ex);
                return false;
            }
            finally
            {
                await SendHealthCheckSignal(1);
                await SafeSetEffectedRows();
                _timeoutTimer?.Stop();
                _timeoutCancelTokenSource?.Dispose();
                _linkedCancelTokenSource?.Dispose();

                await SafeHandleAsync(async () =>
                {
                    var mapperBack = new JobBackMapper(_logger, _baseJobFactory);
                    await mapperBack.MapJobInstancePropertiesBack(_context, this);
                });

                SafeHandle(() => _timeoutTimer?.Dispose());
                if (PlanarJobCommon.Mode == RunningMode.Release) { SafeHandle(() => PlanarMqttClient.Instance.Client.ConnectedAsync -= MqttClient_Connected); }
                // TODO: //// if (PlanarJobCommon.Mode == RunningMode.Release && !_isHosted) { await SafeHandleAsync(() => MqttClient.StopAsync(_context.FireInstanceId)); }
            }
        }

        private async Task SafeSetEffectedRows()
        {
            await SafeHandleAsync(async () =>
            {
                if (PlanarJobCommon.Mode == RunningMode.Release)
                {
                    await PlanarMqttClient.Instance.PublishMessageAsync(
                        _context.FireInstanceId,
                        MessageBrokerChannels.SetEffectedRows,
                        MqttQualityOfServiceLevel.AtLeastOnce,
                        _baseJobFactory.EffectedRows);
                }
            });
        }

        private void LogEndExecute()
        {
            if (Logger.IsEnabled(LogLevel.Debug))
            {
                Logger.LogDebug("End executing job. FireInstanceId: {FireInstanceId}, JobKey: {JobKey}, TriggerKey: {TriggerKey}",
                _context.FireInstanceId,
                _context.JobDetails.Key,
                _context.TriggerDetails.Key.Name);
            }
        }

        private void LogStartExecute()
        {
            if (Logger.IsEnabled(LogLevel.Debug))
            {
                Logger.LogDebug("Start executing job. FireInstanceId: {FireInstanceId}, JobKey: {JobKey}, TriggerKey: {TriggerKey}",
                    _context.FireInstanceId,
                    _context.JobDetails.Key,
                    _context.TriggerDetails.Key.Name);
            }
        }

        internal async Task PrintDebugSummary(bool success)
        {
            if (PlanarJobCommon.Mode == RunningMode.Debug)
            {
                var status = success ? "Success" : "Fail";
                await Console.Out.WriteLineAsync("---------------------------------------");
                Console.ForegroundColor = ConsoleColor.DarkGray;
                await Console.Out.WriteLineAsync(" Summary");
                await Console.Out.WriteLineAsync(" =======");
                await Console.Out.WriteLineAsync($" - Status: {status}");
                await Console.Out.WriteLineAsync($" - Effected Rows: {EffectedRows}");
                await Console.Out.WriteLineAsync($" - Exception Count: {ExceptionCount}");
                await Console.Out.WriteLineAsync($" - Fire Time: {_baseJobFactory.Context.FireTime.DateTime}");
                await Console.Out.WriteLineAsync($" - Job Run Time: {FormatTimeSpan(JobRunTime)}");
                Console.ResetColor();
            }
        }

        internal async Task PrintMergedData()
        {
            if (PlanarJobCommon.Mode == RunningMode.Debug)
            {
                Console.ForegroundColor = ConsoleColor.DarkGray;
                await Console.Out.WriteLineAsync(">> Merged Data");
                await Console.Out.WriteLineAsync("---------------------------------------");

                foreach (var item in _baseJobFactory.Context.MergedJobDataMap)
                {
                    await Console.Out.WriteLineAsync($" {item.Key}: {item.Value}");
                }

                Console.ResetColor();
                await Console.Out.WriteLineAsync("---------------------------------------");
            }
        }

        private static string FormatTimeSpan(TimeSpan timeSpan)
        {
            if (timeSpan.TotalDays >= 1)
            {
                return $"{timeSpan:\\(d\\)\\ hh\\:mm\\:ss}";
            }

            return $"{timeSpan:hh\\:mm\\:ss}";
        }

#if NETSTANDARD2_0

        private async Task OpenMqttConnection()
#else

        private async Task OpenMqttConnection()
#endif
        {
            if (PlanarJobCommon.Mode != RunningMode.Release) { return; }
            if (PlanarMqttClient.IsInitialized && PlanarMqttClient.Instance.IsConnected) { return; }

            var connectTimeout = TimeSpan.FromSeconds(4);

            try
            {
                await InitializeMqttClient(null);
            }
            catch (Exception ex)
            {
                throw new PlanarJobException("Fail to initialize message broker", ex);
            }

            PlanarMqttClient.Instance.Client.ConnectedAsync += MqttClient_Connected;

            try
            {
                for (int i = 0; i < 5; i++)
                {
                    if (await SafeStartMqttClient(connectTimeout)) { return; }
                }
            }
            catch (Exception ex)
            {
                PlanarMqttClient.Instance.Client.ConnectedAsync -= MqttClient_Connected;
                throw;
            }

            throw new PlanarJobException("Fail to initialize message broker. Communication to planar fail");
        }

        private CancellationToken GetContextTimeoutCancellationToken(TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (!_isHosted)
            {
                var timeoutMs = timeout.Add(TimeSpan.FromMinutes(2)).TotalMilliseconds;
                _timeoutTimer = new Timer(timeoutMs);
                _timeoutTimer.Elapsed += async (s, e) => await TimerElapsed();
                _timeoutTimer.Start();
            }

            _timeoutCancelTokenSource = new CancellationTokenSource(timeout);
            _linkedCancelTokenSource = CancellationTokenSource.CreateLinkedTokenSource(_timeoutCancelTokenSource.Token, cancellationToken);
            return _linkedCancelTokenSource.Token;
        }

        private async Task InitializeMqttClient(ILogger? logger)
        {
            if (PlanarJobCommon.Mode != RunningMode.Release) { return; }
            if (_hostedProperties == null)
            {
                await PlanarMqttClient.Initialize(null, _context.JobPort, logger);
            }
            else
            {
                await PlanarMqttClient.Initialize(_hostedProperties.PlanarHostname, _hostedProperties.PlanarPort, logger);
            }
        }

        private async Task<bool> SafeStartMqttClient(TimeSpan connectTimeout)
        {
            if (PlanarJobCommon.Mode != RunningMode.Release) { return true; }

            try
            {
                _executeResetEvent = new AutoResetEvent(false);
                PlanarMqttClient.Instance.Start();
                if (!_executeResetEvent.WaitOne(connectTimeout)) { throw new PlanarJobException("MQTT connection timeout"); }
                await PlanarMqttClient.Instance.Client.PingAsync(CancellationToken.None);
                return true;
            }
            catch
            {
                // TODO: //// await PlanarMqttClient.Instance.Client.StopAsync(_context.FireInstanceId);
                await Task.Delay(500, JobCancelToken);
                return false;
            }
        }

        private async Task SendHealthCheckSignal(int count)
        {
            if (PlanarJobCommon.Mode != RunningMode.Release) { return; }

            for (int i = 0; i < count; i++)
            {
                await PlanarMqttClient.Instance.PublishMessageAsync(
                    _context.FireInstanceId,
                    MessageBrokerChannels.HealthCheck,
                    MqttQualityOfServiceLevel.AtLeastOnce);
                await Task.Delay(50, JobCancelToken);
            }
        }

#if NETSTANDARD2_0

        private void MqttClient_Connected(object sender, EventArgs e)

#else

        private Task MqttClient_Connected(MqttClientConnectedEventArgs args)
#endif
        {
            _executeResetEvent?.Set();
            return Task.CompletedTask;
        }

        private static void SafeHandle(Action action)
        {
            try
            {
                action.Invoke();
            }
            catch
            {
                // *** DO NOTHING *** //
            }
        }

        private static async Task SafeHandleAsync(Func<Task> action)
        {
            try
            {
                await action.Invoke();
            }
            catch
            {
                // *** DO NOTHING *** //
            }
        }

        internal async Task<UnitTestResult> ExecuteUnitTest(
            string json,
            Action<IConfigurationBuilder, IJobExecutionContext> configureAction,
            Action<IConfiguration, IServiceCollection, IJobExecutionContext> registerServicesAction)

        {
            InitializeBaseJobFactory(json);
            ValidateJobExecutionContext(_context);
            InitializeConfiguration(_context, configureAction);
            InitializeDependencyInjection(_context, _baseJobFactory, registerServicesAction);

            Logger = ServiceProvider.GetRequiredService<ILogger>();
            LogVersion();
            await ExecuteJob(_context, JobCancelToken);

            var result = new UnitTestResult
            {
                EffectedRows = EffectedRows,
                Log = BaseLogger.LogText
            };

            return result;
        }

#if NETSTANDARD2_0

        private static void ValidateMaxLength(string value, int length, string name)
#else

        private static void ValidateMaxLength(string? value, int length, string name)
#endif
        {
            if (value != null && value.Length > length)
            {
                throw new PlanarJobException($"{name} length is invalid. maximum length is {length}".Trim());
            }
        }

        private static void ValidateFutureDate(DateTime date, string name)
        {
            if (date <= DateTime.Now)
            {
                throw new PlanarJobException($"{name} must be greater then now");
            }
        }

        private static void ValidateRequired(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new PlanarJobException($"{name} is required");
            }
        }

        private static void ValidateNotZero(TimeSpan? value, string name)
        {
            if (value != null && value == TimeSpan.Zero)
            {
                throw new PlanarJobException($"{name} is invalid. ${name} must be greater then 0");
            }
        }

        public void AddAggregateException(Exception ex, int maxItems = 25)
        {
            _baseJobFactory.AddAggregateException(ex, maxItems);
        }

        public void CheckAggregateException()
        {
            _baseJobFactory.CheckAggregateException();
        }

        public void RaiseCustomEvent(CustomMonitorEvents customMonitorEvents, string message)
        {
            _baseJobFactory.RaiseCustomEvent(customMonitorEvents, message);
        }

        public DateTime Now()
        {
            return _baseJobFactory.Now();
        }

#if NETSTANDARD2_0

        public async Task PutJobDataAsync(string key, object value)
#else

        public async Task PutJobDataAsync(string key, object? value)
#endif
        {
            ValidateSystemDataKey(key);
            ValidateMaxLength(Convert.ToString(value), 1000, "value");

            var data = _context.JobDetails.JobDataMap;
            if (data.Count >= Consts.MaximumJobDataItems && !ContainsKey(key, data))
            {
                throw new PlanarJobException($"Job data items exceeded maximum limit of {Consts.MaximumJobDataItems}");
            }

            await _baseJobFactory.PutJobDataAsync(key, value);
        }

        public async Task RemoveJobDataAsync(string key)
        {
            await _baseJobFactory.RemoveJobDataAsync(key);
        }

        public async Task RemoveTriggerDataAsync(string key)
        {
            await _baseJobFactory.RemoveTriggerDataAsync(key);
        }

        public async Task ClearJobDataAsync()
        {
            await _baseJobFactory.ClearJobDataAsync();
        }

        public async Task ClearTriggerDataAsync()
        {
            await _baseJobFactory.ClearTriggerDataAsync();
        }

#if NETSTANDARD2_0

        public async Task PutTriggerDataAsync(string key, object value)
#else

        public async Task PutTriggerDataAsync(string key, object? value)
#endif
        {
            ValidateSystemDataKey(key);
            ValidateMaxLength(Convert.ToString(value), 1000, "value");

            var data = _context.TriggerDetails.TriggerDataMap;
            if (data.Count >= Consts.MaximumJobDataItems && !ContainsKey(key, data))
            {
                throw new PlanarJobException($"Trigger data items exceeded maximum limit of {Consts.MaximumJobDataItems}");
            }

            await _baseJobFactory.PutTriggerDataAsync(key, value);
        }

        public void UpdateProgress(byte value)
        {
            _baseJobFactory.UpdateProgress(value);
        }

        public void UpdateProgress(long current, long total)
        {
            _baseJobFactory.UpdateProgress(current, total);
        }

        public void IncreaseEffectedRows(int value = 1)
        {
            _baseJobFactory.IncreaseEffectedRows(value);
        }

        public void SetEffectedRows(int value)
        {
            _baseJobFactory.SetEffectedRows(value);
        }

#if NETSTANDARD2_0

        public Task InvokeJobAsync(string id, InvokeJobOptions options = null)

#else

        public Task InvokeJobAsync(string id, InvokeJobOptions? options = null)
#endif
        {
            ValidateJobId(id);
            ValidateInvokeOptions(options);
            return _baseJobFactory.InvokeJobAsync(id, options);
        }

#if NETSTANDARD2_0

        public Task QueueInvokeJobAsync(string id, DateTime dueDate, InvokeJobOptions options = null)
#else

        public void QueueInvokeJob(string id, DateTime dueDate, InvokeJobOptions? options = null)
#endif
        {
            ValidateFutureDate(dueDate, nameof(dueDate));
            ValidateJobId(id);
            ValidateInvokeOptions(options);

            _baseJobFactory.QueueInvokeJob(id, dueDate, options);
        }

        private static void FilterJobData(IDataMap dictionary)
        {
            var toRemove = dictionary
                .Where(k => !Consts.IsDataKeyValid(k.Key))
                .Select(pair => pair.Key)
                .ToList();

            foreach (var key in toRemove)
            {
                ((DataMap)dictionary).Remove(key);
            }
        }

#if NETSTANDARD2_0

        private static void ValidateMinLength(string value, int length, string name)
#else

        private static void ValidateMinLength(string? value, int length, string name)
#endif
        {
            if (value != null && value.Length < length)
            {
                throw new PlanarJobException($"{name} length is invalid. minimum length is {length}".Trim());
            }
        }

#if NETSTANDARD2_0

        private static void ValidateRange(string value, int from, int to, string name)
#else

        private static void ValidateRange(string? value, int from, int to, string name)
#endif

        {
            ValidateMinLength(value, from, name);
            ValidateMaxLength(value, to, name);
        }

        private static void ValidateSystemDataKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new PlanarJobException("key is required");
            }

            if (key.StartsWith(Consts.ConstPrefix))
            {
                throw new PlanarJobException($"date '{key}' is system data key and it should not be modified");
            }

            if (!Consts.IsDataKeyValid(key))
            {
                throw new PlanarJobException($"date '{key}' is invalid data key");
            }

            ValidateRange(key, 1, 100, "key");
        }

        private static bool ContainsKey(string key, IDataMap data)
        {
            return data.Any(k => string.Equals(k.Key, key, StringComparison.OrdinalIgnoreCase));
        }

        private async Task HandleException(Exception ex)
        {
            if (PlanarJobCommon.Mode == RunningMode.Debug)
            {
                var text = BaseJobFactory.GetExceptionText(ex);
                Console.ForegroundColor = ConsoleColor.Red;
                await Console.Error.WriteLineAsync(text);
                Console.ResetColor();
            }
            else if (PlanarJobCommon.Mode == RunningMode.Release)
            {
                _baseJobFactory.ReportException(ex);
            }
        }

        private readonly static JsonSerializerOptions _jsonSerializerOptions = new()
        {
            Converters =
                    {
                        new TypeMappingConverter<IJobDetail, JobDetail>(),
                        new TypeMappingConverter<ITriggerDetail, TriggerDetail>(),
                        new TypeMappingConverter<IKey, Key>(),
                        new DataMapConvertor()
                    }
        };

        private void InitializeBaseJobFactory(string json)
        {
            try
            {
                var ctx = JsonSerializer.Deserialize<JobExecutionContext>(json, _jsonSerializerOptions) ??
                    throw new PlanarJobException("Fail to initialize JobExecutionContext from json (error 7379)");

                ValidateJobExecutionContext(ctx);

                _baseJobFactory = new BaseJobFactory(ctx, JobCancelToken);

                FilterJobData(ctx.JobDetails.JobDataMap);
                FilterJobData(ctx.TriggerDetails.TriggerDataMap);

                ctx.FillMergedJobDataMap();

                // Debug mode need to manually read settings file/s
                if (PlanarJobCommon.Mode == RunningMode.Debug)
                {
                    var settings = JobSettingsLoader.LoadJobSettings(null, ctx.JobSettings);
                    ctx.JobSettings = ctx.JobSettings.Merge(settings);

#if NETSTANDARD2_0
                    ctx.JobSettings = new Dictionary<string, string>(settings);
#else
                    ctx.JobSettings = new Dictionary<string, string?>(settings);
#endif
                }

                _context = ctx;
            }
            catch (Exception ex)
            {
                throw new PlanarJobException("Fail to initialize job", ex);
            }
        }

        private static void ValidateJobExecutionContext(JobExecutionContext ctx)
        {
            if (string.IsNullOrWhiteSpace(ctx.FireInstanceId))
            {
                throw new PlanarJobException("FireInstanceId property in job context is required");
            }

            if (ctx.JobDetails == null)
            {
                throw new PlanarJobException("JobDetails property in job context is required");
            }

            if (ctx.TriggerDetails == null)
            {
                throw new PlanarJobException("TriggerDetails property in job context is required");
            }

            if (ctx.JobDetails.Key == null)
            {
                throw new PlanarJobException("JobDetails.Key property in job context is required");
            }

            if (string.IsNullOrWhiteSpace(ctx.JobDetails.Key.Name))
            {
                throw new PlanarJobException("JobDetails.Key.Name property in job context is required");
            }
        }

        private void InitializeConfiguration(JobExecutionContext context, Action<IConfigurationBuilder, IJobExecutionContext> configureAction)
        {
            _inConfiguration = true;
            var builder = new ConfigurationBuilder();
            builder.AddInMemoryCollection(context.JobSettings);

            if (_isHosted) // load configuration from job settings.yml file in hosted mode
            {
                const string settingsFilename = "JobSettings.yml";
                var environmentSettingsFilename = $"JobSettings.{context.Environment}.yml";
                builder.AddYamlFile(settingsFilename, optional: true, reloadOnChange: false);
                builder.AddYamlFile(environmentSettingsFilename, optional: true, reloadOnChange: false);

                var attribute = GetConfigAttribute();
                if (attribute != null)
                {
                    if (!string.IsNullOrWhiteSpace(attribute.Filename))
                    {
                        builder.AddYamlFile(attribute.Filename, optional: false, reloadOnChange: false);
                    }

                    var filename = attribute.GetEnvironmentFilename(context.Environment);
                    if (!string.IsNullOrWhiteSpace(filename))
                    {
                        builder.AddYamlFile(filename, optional: true, reloadOnChange: false);
                    }
                }
            }

            try
            {
                configureAction.Invoke(builder, context);
            }
            catch (Exception ex)
            {
                throw new PlanarJobException($"Fail to initialize job at {nameof(Configure)}(...) method implementation", ex);
            }
            finally
            {
                _inConfiguration = false;
                try
                {
                    _configuration = builder.Build();
                }
                finally
                {
                    _configuration ??= new ConfigurationBuilder().Build();
                }
            }
        }

#if NETSTANDARD2_0

        private JobConfigAttribute GetConfigAttribute()
#else

        private JobConfigAttribute? GetConfigAttribute()
#endif
        {
            var attribute = GetType().GetCustomAttribute<JobConfigAttribute>(inherit: true);
            return attribute;
        }

        private void InitializeDependencyInjection(JobExecutionContext context, BaseJobFactory baseJobFactory, Action<IConfiguration, IServiceCollection, IJobExecutionContext> registerServicesAction)
        {
            var services = new ServiceCollection();
            services.AddSingleton(Configuration);
            services.AddSingleton<IJobExecutionContext>(context);
            services.AddSingleton<IBaseJob>(baseJobFactory);
            services.AddSingleton<ILogger, PlanarLogger>();
            services.AddSingleton(typeof(ILogger<>), typeof(PlanarLogger<>));

            if (_hostedProperties != null)
            {
                foreach (var item in _hostedProperties.HostSingletonTypes)
                {
                    services.AddSingleton(item, p => _hostedProperties.Host.Services.GetRequiredService(item));
                }
            }

            try
            {
                registerServicesAction.Invoke(Configuration, services, context);
            }
            catch (Exception ex)
            {
                throw new PlanarJobException($"Fail to initialize job at {nameof(RegisterServices)}(...) method implementation", ex);
            }
            finally
            {
                _provider = services.BuildServiceProvider();
            }
        }

        private void LogVersion()
        {
            if (Version == null) { return; }
            if (Logger.IsEnabled(LogLevel.Information))
            {
                Logger.LogInformation("job version: {Version}", Version);
            }
        }

        private async Task TimerElapsed()
        {
            try
            {
                var ex = new PlanarJobException("Execution timeout. Terminate application");
                await HandleException(ex);
            }
            catch
            {
                // *** DO NOTHING ***
            }

            try
            {
                // TODO: //// await MqttClient.StopAsync(_context.FireInstanceId);
                _timeoutTimer?.Dispose();
            }
            catch
            {
                // *** DO NOTHING ***
            }

            if (!_isHosted) { Environment.Exit(-1); }
        }

        private static void ValidateJobId(string id)
        {
            ValidateRequired(id, nameof(id));
            ValidateRange(id, 11, 101, nameof(id));
        }

#if NETSTANDARD2_0

        private static void ValidateInvokeOptions(InvokeJobOptions options)
#else

        private static void ValidateInvokeOptions(InvokeJobOptions? options)
#endif
        {
            if (options == null) { return; }

            ValidateNotZero(options.Timeout, $"{nameof(options)}.{nameof(options.Timeout)}");
            ValidateDataMap(options.Data);
        }

#if NETSTANDARD2_0

        private static void ValidateDataMap(Dictionary<string, string> data)
#else

        private static void ValidateDataMap(Dictionary<string, string?>? data)
#endif

        {
            if (data == null || data.Count == 0) { return; }

            if (data.Count > Consts.MaximumJobDataItems)
            {
                throw new PlanarJobException($"options.Data has more then {Consts.MaximumJobDataItems:N0} items");
            }

            foreach (var item in data)
            {
                ValidateMaxLength(item.Key, 1000, $"options.Data.{item.Key}");
                ValidateMaxLength(item.Value, 1000, $"options.Data.{item.Value}");
            }

            var invalidKeys = data
                .Where(item => !Consts.IsDataKeyValid(item.Key))
                .Select(item => item.Key)
                .ToList();

            if (invalidKeys.Count > 0)
            {
                var keys = string.Join(",", invalidKeys);
                throw new PlanarJobException($"options.Data key(s) '{keys}' is invalid");
            }
        }
    }
}