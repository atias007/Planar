using Microsoft.Extensions.Logging;
using MQTTnet.Protocol;
using Planar.CLI.CliGeneral;
using Planar.Common;
using System;
using System.Text;
using System.Threading;

namespace Planar.Job.Logger
{
    internal abstract class BaseLogger
    {
        private static readonly StringBuilder _logBuilder = new();
        private static readonly Lock _locker = new();
        private readonly string _fireInstanceId;

        protected BaseLogger(string fireInstanceId)
        {
            _fireInstanceId = fireInstanceId;
        }

        public static string LogText => _logBuilder.ToString();

        protected void Log(LogLevel logLevel, string message)
        {
            var entity = new LogEntity { Message = message, Level = logLevel };

            // There is no MQTT client in debug mode and unit tests
            if (PlanarMqttClient.IsInitialized)
            {
                PlanarMqttClient.Instance.EnqueueMessage(
                    _fireInstanceId,
                    MessageBrokerChannels.AppendLog,
                    MqttQualityOfServiceLevel.ExactlyOnce,
                    entity);
            }

            LogToConsole(entity.ToString());
        }

        protected static void LogToConsole(string message)
        {
            lock (_locker)
            {
                SetLogLineColor(message);
                Console.WriteLine(message);
                Console.ResetColor();

                _logBuilder.AppendLine(message);
            }
        }

        private static void SetLogLineColor(string message)
        {
            var color = CliFormat.GetLogLineColor(message);

#if NETSTANDARD2_0
            switch (color)
            {
                case "red":
                    Console.ForegroundColor = ConsoleColor.Red;
                    break;

                case "wheat1":
                    Console.ForegroundColor = ConsoleColor.DarkYellow;
                    break;

                case "deepskyblue1":
                    Console.ForegroundColor = ConsoleColor.DarkCyan;
                    break;

                case "magenta1":
                    Console.ForegroundColor = ConsoleColor.Magenta;
                    break;

                case "lightsalmon1":
                    Console.ForegroundColor = ConsoleColor.DarkGreen;
                    break;

                default:
                    Console.ForegroundColor = ConsoleColor.White;
                    break;
            }
#else

            Console.ForegroundColor = color switch
            {
                "red" => ConsoleColor.Red,
                "wheat1" => ConsoleColor.DarkYellow,
                "deepskyblue1" => ConsoleColor.DarkCyan,
                "magenta1" => ConsoleColor.Magenta,
                "lightsalmon1" => ConsoleColor.DarkGreen,
                _ => ConsoleColor.White,
            };
#endif
        }
    }

    internal class PlanarLogger<TContext> : BaseLogger, ILogger<TContext>
    {
        public PlanarLogger(IBaseJob baseJob) : base(baseJob.Context.FireInstanceId)
        {
        }

#if NETSTANDARD2_0

        public IDisposable BeginScope<TState>(TState state) => default;

#else

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => default;

#endif

        public bool IsEnabled(LogLevel logLevel) => true;

#if NETSTANDARD2_0

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
#else

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
#endif
        {
            if (!IsEnabled(logLevel)) { return; }

            var message = $"<{typeof(TContext).Name}> {formatter(state, exception)}";
            Log(logLevel, message);

            if (exception != null)
            {
                message = $"<{typeof(TContext).Name}> {exception}";
                Log(logLevel, message);
            }
        }
    }

    internal class PlanarLogger : BaseLogger, ILogger
    {
        public PlanarLogger(IBaseJob baseJob) : base(baseJob.Context.FireInstanceId)
        {
        }

#if NETSTANDARD2_0

        public IDisposable BeginScope<TState>(TState state) => default;

#else

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => default;

#endif

        public bool IsEnabled(LogLevel logLevel) => true;

#if NETSTANDARD2_0

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
#else

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
#endif
        {
            if (!IsEnabled(logLevel)) { return; }

            var message = $"{formatter(state, exception)}";
            Log(logLevel, message);

            if (exception != null)
            {
                Log(logLevel, exception.ToString());
            }
        }
    }
}