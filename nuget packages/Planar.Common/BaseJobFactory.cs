using MQTTnet.Protocol;
using Planar.Common;
using PlanarJobInner;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Job
{
    internal class BaseJobFactory : IBaseJob
    {
        private static readonly Lock Locker = new();
        private readonly SemaphoreSlim _semaphoreSlim = new(1, 1);
        private readonly bool _isNowOverrideValueExists;
        private readonly DateTime? _nowOverrideValue;
        private readonly IJobExecutionContext _context;
        private readonly List<Exception> _exceptions = [];
        private readonly Stopwatch _stopWatch = new();
        private readonly CancellationToken _jobCancelToken;
        private int? _effectedRows;
        private int? _progress;
        private int _counter;

        public BaseJobFactory(IJobExecutionContext context, CancellationToken jobCancelToken)
        {
            _context = context;
            _jobCancelToken = jobCancelToken;
            _isNowOverrideValueExists = _context.MergedJobDataMap.Exists(Consts.NowOverrideValue);
            if (_isNowOverrideValueExists)
            {
                var stringValue = _context.MergedJobDataMap.Get(Consts.NowOverrideValue);
                if (DateTime.TryParse(stringValue, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out DateTime dateValue))
                {
                    _nowOverrideValue = dateValue;
                }
            }
        }

        #region Context

        public IJobExecutionContext Context => _context;

        #endregion Context

        #region Timing

        public void StartTiming()
        {
            _stopWatch.Restart();
        }

        public void StopTiming()
        {
            _stopWatch.Stop();
        }

        public TimeSpan JobRunTime
        {
            get
            {
                return TimeSpan.FromMilliseconds(_stopWatch.ElapsedMilliseconds);
            }
        }

        public DateTime Now()
        {
            if (_isNowOverrideValueExists && _nowOverrideValue != null)
            {
                return _nowOverrideValue.Value;
            }

            return DateTime.Now;
        }

        #endregion Timing

        #region AggregateException

        public void AddAggregateException(Exception ex, int maxItems = 25)
        {
            if (ex == null) { return; }
            Guards.ThrowIfGreaterThan(maxItems, 1000, nameof(maxItems));
            lock (Locker)
            {
                var message = new ExceptionDto(ex);
                _exceptions.Add(ex);
                EnqueueMessage(MessageBrokerChannels.AddAggregateException, MqttQualityOfServiceLevel.ExactlyOnce, message);
                if (_exceptions.Count >= maxItems)
                {
                    var topEx = new PlanarJobAggregateException($"Aggregate exception items exceeded maximum limit of {maxItems:N0} exceptions");
                    _exceptions.Insert(0, topEx);
                    CheckAggregateException();
                }
            }
        }

        public void CheckAggregateException()
        {
            lock (Locker)
            {
                if (_exceptions == null || _exceptions.Count == 0)
                {
                    return;
                }

                if (_exceptions.Count == 1)
                {
                    throw _exceptions[0];
                }

                throw new PlanarJobAggregateException($"There is {_exceptions.Count} aggregate exception", _exceptions);
            }
        }

        public int ExceptionCount => _exceptions.Count;

        #endregion AggregateException

        #region Data

        public async Task PutJobDataAsync(string key, object? value)
        {
            var message = new { Key = key, Value = value };
            await PublishMessageAsync(MessageBrokerChannels.PutJobData, MqttQualityOfServiceLevel.ExactlyOnce, message);
        }

        public async Task PutTriggerDataAsync(string key, object? value)
        {
            var message = new { Key = key, Value = value };
            await PublishMessageAsync(MessageBrokerChannels.PutTriggerData, MqttQualityOfServiceLevel.ExactlyOnce, message);
        }

        public async Task RemoveJobDataAsync(string key)
        {
            var message = new { Key = key };
            await PublishMessageAsync(MessageBrokerChannels.RemoveJobData, MqttQualityOfServiceLevel.ExactlyOnce, message);
        }

        public async Task RemoveTriggerDataAsync(string key)
        {
            var message = new { Key = key };
            await PublishMessageAsync(MessageBrokerChannels.RemoveTriggerData, MqttQualityOfServiceLevel.ExactlyOnce, message);
        }

        public async Task ClearJobDataAsync()
        {
            var message = new { };
            await PublishMessageAsync(MessageBrokerChannels.ClearJobData, MqttQualityOfServiceLevel.ExactlyOnce, message);
        }

        public async Task ClearTriggerDataAsync()
        {
            var message = new { };
            await PublishMessageAsync(MessageBrokerChannels.ClearTriggerData, MqttQualityOfServiceLevel.ExactlyOnce, message);
        }

        #endregion Data

        #region EffectedRows

        public int? EffectedRows
        {
            get { return _effectedRows; }
        }

        public void IncreaseEffectedRows(int value = 1)
        {
            lock (Locker)
            {
                _effectedRows = (_effectedRows ?? 0) + value;
            }

            SetEffectedRows(_effectedRows.GetValueOrDefault());
        }

        public void SetEffectedRows(int value)
        {
            if (_effectedRows == value) { return; }
            lock (Locker)
            {
                _effectedRows = value;
                if (
                    (_counter > 1_000 && _counter <= 100_000 && _counter % 100 == 0) ||
                    (_counter > 100_000 && _counter <= 1_000_000 && _counter % 1_000 == 0) ||
                    (_counter > 1_000_000 && _counter <= 100_000_000 && _counter % 100_000 == 0) ||
                    (_counter > 100_000_000 && _counter % 1_000_000 == 0)
                    )
                {
                    EnqueueMessage(MessageBrokerChannels.SetEffectedRows, MqttQualityOfServiceLevel.AtLeastOnce, value);
                }
            }

            Interlocked.Increment(ref _counter);
        }

        #endregion EffectedRows

        #region Inner

        internal void ReportException(Exception ex)
        {
            var text = GetExceptionText(ex);
            var innerEx = GetMostInnerException(ex);
            var dto = new PlanarJobExecutionExceptionDto
            {
                ExceptionText = text,
                Message = ex.Message,
                MostInnerExceptionText = GetExceptionText(innerEx),
                MostInnerMessage = innerEx.Message,
            };

            EnqueueMessage(MessageBrokerChannels.ReportExceptionV2, MqttQualityOfServiceLevel.ExactlyOnce, dto);
        }

        private static Exception GetMostInnerException(Exception ex)
        {
            var innerException = ex;
            while (innerException.InnerException != null)
            {
                innerException = innerException.InnerException;
            }

            return innerException;
        }

        internal static string GetExceptionText(Exception ex)
        {
            var hide = HideStackTrace(ex);
            if (hide) { return ex.Message; }

            const char nl = '\n';
            var lines = ex.ToString().Split(nl);
            var filterLines = lines
                .Where(l => !l.Contains($"{nameof(Planar)}.{nameof(Job)}\\{nameof(BaseJob)}.cs"))
                .Select(l => l?.TrimEnd());

            var text = string.Join(Environment.NewLine, filterLines);
            text = text.Trim();
            const int maxChars = 100_000;

            if (text.Length > maxChars)
            {
                text = $"{text.Substring(0, maxChars)}...\r\n(exception text truncated because its contains more than {maxChars:N0} characters)";
            }

            return text;
        }

        public static bool HideStackTrace(Exception ex)
        {
            try
            {
                const string propertyName = "HideStackTraceFromPlanar";
                var props = ex.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
                if (props != null)
                {
                    var value = props.GetValue(ex);
                    if (value is bool v)
                    {
                        return v;
                    }
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        #endregion Inner

        #region Progress

        public void UpdateProgress(byte value)
        {
            if (_progress == value) { return; }

            lock (Locker)
            {
                _progress = value;
                EnqueueMessage(MessageBrokerChannels.UpdateProgress, MqttQualityOfServiceLevel.AtLeastOnce, value);
            }
        }

        public void UpdateProgress(long current, long total)
        {
            var value = CalcProgress(current, total);
            UpdateProgress(value);
        }

        private static byte CalcProgress(long current, long total)
        {
            var percentage = 1.0 * current / total * 100;
            if (percentage > byte.MaxValue) { percentage = byte.MaxValue; }
            if (percentage < byte.MinValue) { percentage = byte.MinValue; }
            var result = Convert.ToByte(percentage);
            return result;
        }

        #endregion Progress

        #region Monitor

        public void RaiseCustomEvent(CustomMonitorEvents customMonitorEvents, string message)
        {
            lock (Locker)
            {
                var number = ((int)customMonitorEvents) - 399;
                var entity = new { Number = number, Message = message };
                EnqueueMessage(MessageBrokerChannels.MonitorCustomEvent, MqttQualityOfServiceLevel.ExactlyOnce, entity);
            }
        }

        #endregion Monitor

        #region InvokeJob

        public async Task InvokeJobAsync(string id, InvokeJobOptions? options = null)
        {
            ValidateInvokeJobOptions(options);
            await _semaphoreSlim.WaitAsync(_jobCancelToken);
            try
            {
                var entity = new { Id = id, Options = options };
                await PublishMessageAsync(MessageBrokerChannels.InvokeJob, MqttQualityOfServiceLevel.ExactlyOnce, entity);
            }
            finally
            {
                _semaphoreSlim.Release();
            }
        }

        public void QueueInvokeJob(string id, DateTime dueDate, InvokeJobOptions? options = null)
        {
            ValidateInvokeJobOptions(options);

            lock (Locker)
            {
                var entity = new { Id = id, DueDate = dueDate, Options = options };
                EnqueueMessage(MessageBrokerChannels.QueueInvokeJob, MqttQualityOfServiceLevel.ExactlyOnce, entity);
            }
        }

        private static void ValidateInvokeJobOptions(InvokeJobOptions? options)
        {
            if (options == null) { return; }
            if (options.MaxRetries.HasValue && !options.RetrySpan.HasValue)
            {
                throw new PlanarJobException("RetrySpan value must be set when MaxRetries is specified");
            }

            if (options.RetrySpan.HasValue && !options.MaxRetries.HasValue)
            {
                throw new PlanarJobException("MaxRetries value must be set when RetrySpan is specified");
            }
        }

        #endregion InvokeJob

        private async Task PublishMessageAsync(MessageBrokerChannels channel, MqttQualityOfServiceLevel qos, object? message)
        {
            if (!PlanarMqttClient.IsInitialized) { return; } // debug mode and unit tests
            await PlanarMqttClient.Instance.PublishMessageAsync(_context.FireInstanceId, channel, qos, message);
        }

        private void EnqueueMessage(MessageBrokerChannels channel, MqttQualityOfServiceLevel qos, object? message)
        {
            if (!PlanarMqttClient.IsInitialized) { return; } // debug mode and unit tests
            PlanarMqttClient.Instance.EnqueueMessage(_context.FireInstanceId, channel, qos, message);
        }
    }
}