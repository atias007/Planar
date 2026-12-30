using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Job.Attributes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using Timer = System.Timers.Timer;

namespace Planar.Job
{
    public static class PlanarJobCommon
    {
        private readonly static CancellationTokenSource _mainCancellationTokenSource = new();
        internal static CancellationToken MainCancellationToken => _mainCancellationTokenSource.Token;

#if NETSTANDARD2_0
        internal static string Environment { get; set; }
#else
        internal static string Environment { get; set; } = null!;
#endif

        internal static PlanarJobDebugger Debugger { get; } = new PlanarJobDebugger();
        internal static List<Argument> Arguments { get; set; } = [];
        internal static RunningMode Mode { get; set; } = RunningMode.Release;

        internal static PlanarJobStartProperties Properties { get; set; } = PlanarJobStartProperties.Default;

        private static Type ShowJobMenu(IHostedJobProperties properties)
        {
            var jobTypes = properties.JobTypes.Select(d => d).ToList();
            if (jobTypes.Count == 1) { return jobTypes[0]; }
            Console.WriteLine("> Multiple job definitions found. Please select a job to execute:");
            Console.WriteLine();
            var index = 1;
            foreach (var jobType in jobTypes)
            {
                var name = GetJobTypeName(jobType);
                PrintMenuItem(name, index.ToString());
                index++;
            }
            Console.WriteLine();

            while (true)
            {
                var selectedIndex = GetMenuItem(quiet: false, jobTypes.Count, withDefault: false);
                if (selectedIndex == null || selectedIndex <= 0 || selectedIndex > jobTypes.Count)
                {
                    continue;
                }

                Console.WriteLine("------------------");
                Console.WriteLine();

                return jobTypes[selectedIndex.Value - 1];
            }
        }

        private static string GetJobTypeName(Type jobType)
        {
            var jobNameAttribute = jobType.GetCustomAttribute<JobNameAttribute>(inherit: true);
            var name = jobNameAttribute?.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = jobType.FullName;
            }

            return name ?? string.Empty;
        }

        private static void Dispose()
        {
            _mainCancellationTokenSource.Dispose();
        }

        internal static void Cancel()
        {
            _mainCancellationTokenSource.Cancel();
        }

        internal static void SafeDispose()
        {
            try
            {
                Dispose();
            }
            catch
            {
                // *** DO NOTHING, we are shutting down anyway, just try best effort to cancel running jobs *** //
            }
        }

        internal static string ShowProfilesMenu(Type JobType)
        {
            int? selectedIndex;

            var profiles = Debugger.Profiles.Where(p => !p.Value.JobTypes.Any() || p.Value.JobTypes.Contains(JobType)).ToList();
            var hasProfiles = profiles.Count > 0;
            if (hasProfiles)
            {
                Console.Write("> Please select the profile code to start executing ");
            }
            else
            {
                Console.Write("> Please press [Enter] to start executing ");
            }

            Console.ForegroundColor = ConsoleColor.Magenta;
            var name = GetJobTypeName(JobType);
            Console.Write(name);
            Console.ResetColor();
            Console.WriteLine();
            Console.WriteLine();

            var index = 1;
            foreach (var p in profiles)
            {
                PrintMenuItem(p.Key, index.ToString());
                index++;
            }

            if (hasProfiles)
            {
                Console.WriteLine("------------------");
                PrintMenuItem("<Default>", "Enter");
                Console.WriteLine();
            }

            selectedIndex = GetMenuItem(quiet: !hasProfiles, profiles.Count, withDefault: true);

            MockJobExecutionContext context;
            IExecuteJobProperties properties;
            if (selectedIndex == null)
            {
                properties = new ExecuteJobPropertiesBuilder().SetDevelopmentEnvironment().Build();
                context = new MockJobExecutionContext(properties);
            }
            else
            {
                properties = profiles.ToArray()[selectedIndex.Value - 1].Value;
                context = new MockJobExecutionContext(properties);
            }

            Environment = properties.Environment;
            var json = JsonSerializer.Serialize(context);
            return json;
        }

        internal static void InitArguments()
        {
            var source = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < source.Length; i++)
            {
                Arguments.Add(new Argument { Key = source[i] });
            }

            for (int i = 1; i < Arguments.Count; i++)
            {
                var item1 = Arguments[i - 1];
                var item2 = Arguments[i];

                if (IsKeyArgument(item1) && !IsKeyArgument(item2))
                {
                    item1.Value = item2.Key;
                    item2.Key = null;
#pragma warning disable S127 // "for" loop stop conditions should be invariant
                    i++;
#pragma warning restore S127 // "for" loop stop conditions should be invariant
                }
            }
        }

#if NETSTANDARD2_0

        internal static Argument GetArgument(string key)
#else

        internal static Argument? GetArgument(string key)
#endif
        {
            return Arguments.Find(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));
        }

        private static int? GetMenuItem(bool quiet, int maxIndex, bool withDefault)
        {
            int index = 0;
            var valid = false;
            while (!valid)
            {
                if (!quiet) { Console.Write("Enter number: "); }
                using var timer = new Timer(60_000);
                timer.Elapsed += TimerElapsed;
                timer.Start();
                var selected = Console.ReadLine();
                timer.Stop();
                if (string.IsNullOrEmpty(selected))
                {
                    if (withDefault)
                    {
                        if (!quiet) { Console.WriteLine("<Default>"); }
                        return null;
                    }
                    else
                    {
                        ShowErrorMenu("Selected value is empty");
                        continue;
                    }
                }

                if (!int.TryParse(selected, out index))
                {
                    ShowErrorMenu($"Selected value '{selected}' is not valid numeric value");
                }
                else if (index > maxIndex || index <= 0)
                {
                    ShowErrorMenu($"Selected value '{index}' does not exist");
                }
                else
                {
                    valid = true;
                }
            }

            return index;
        }

#if NETSTANDARD2_0

        internal static void TimerElapsed(object sender, ElapsedEventArgs e)
#else

        internal static void TimerElapsed(object? sender, ElapsedEventArgs e)
#endif
        {
            Console.BackgroundColor = ConsoleColor.Red;
            Console.WriteLine("User input timeout. Terminate application");
            Console.ResetColor();
            System.Environment.Exit(-1);
        }

        internal static bool HasArgument(string key)
        {
            return Arguments.Exists(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsKeyArgument(Argument arg)
        {
            if (string.IsNullOrEmpty(arg.Key)) { return false; }
            const string template = "^--[a-z,A-Z]";
            return Regex.IsMatch(arg.Key, template, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        }

        private static void PrintMenuItem(string text, string key)
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write($"[{key}] ");
            Console.ResetColor();
            Console.WriteLine(text);
        }

        private static void ShowErrorMenu(string message)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine(message);
            Console.ResetColor();
        }

        public static async Task<bool> Debug(IHostedJobProperties properties)
        {
            if (Mode != RunningMode.Debug) { return false; }
            var type = ShowJobMenu(properties);
            return await Debug(type, properties, _mainCancellationTokenSource.Token);
        }

        private static async Task<bool> Debug(Type jobType, IHostedJobProperties properties, CancellationToken cancellationToken)
        {
            if (Mode != RunningMode.Debug) { return false; }

            var json = ShowProfilesMenu(jobType);

            await Console.Out.WriteLineAsync("---------------------------------------");
            await Console.Out.WriteAsync(">> Environment: ");
            Console.ForegroundColor = ConsoleColor.DarkYellow;
            await Console.Out.WriteLineAsync(Environment);
            Console.ResetColor();
            await Console.Out.WriteLineAsync("---------------------------------------");

            var (Success, Instance) = await Execute(jobType, hostedProperties: properties, json, cancellationToken);

            await Instance.PrintDebugSummary(Success);
            await Console.Out.WriteLineAsync("---------------------------------------");
            await Console.Out.WriteLineAsync(">> Press any key to exit");
            await Console.Out.WriteLineAsync("---------------------------------------");

            using var timer = new Timer(60_000);
            timer.Elapsed += TimerElapsed;
            timer.Start();
            Console.ReadKey(true);
            timer.Stop();

            return true;
        }

        internal static async Task<(bool Success, BaseJob Instance)> Execute(Type jobType, IHostedJobProperties? hostedProperties, string json, CancellationToken cancellationToken)
        {
            var instance = GetInstance(jobType);
            return (await instance.Execute(json, hostedProperties, cancellationToken), instance);
        }

        public async static Task StartHealthCheck(IHostedJobProperties properties, ILogger logger)
        {
            if (Mode == RunningMode.Debug) { return; }

#if DEBUG
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
#else
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
#endif
            try
            {
                await ExecutePing(properties, logger);

                while (await timer.WaitForNextTickAsync(_mainCancellationTokenSource.Token))
                {
                    await ExecutePing(properties, logger);
                }
            }
            catch (Exception ex)
            {
                // Normal shutdown.
                if (_mainCancellationTokenSource.Token.IsCancellationRequested) { return; }

                logger.LogWarning(ex, "Failed to ping Planar server ({Hostname}:{Port}). Will retry in 15 minutes", properties.PlanarHostname, properties.PlanarPort);
            }
        }

        private async static Task ExecutePing(IHostedJobProperties properties, ILogger logger, int count = 0)
        {
            if (!PlanarMqttClient.IsInitialized)
            {
                try
                {
                    logger.LogInformation("Opening Planar MQTT client connection ({Hostname}:{Port})", properties.PlanarHostname, properties.PlanarPort);
                    await PlanarMqttClient.Initialize(properties.PlanarHostname, properties.PlanarPort, logger);
                    PlanarMqttClient.Instance.Start();
                    logger.LogInformation("Waiting 3 seconds for Planar MQTT client to connect");
                    await Task.Delay(3_000, _mainCancellationTokenSource.Token);
                }
                catch (Exception ex)
                {
                    if (_mainCancellationTokenSource.Token.IsCancellationRequested) { return; }
                    logger.LogWarning(ex, "Failed to initialize Planar MQTT client ({Hostname}:{Port}). Will retry in 15 minutes", properties.PlanarHostname, properties.PlanarPort);
                }
            }

            try
            {
                await PlanarMqttClient.Instance.Client.PingAsync(CancellationToken.None);
                if (_mainCancellationTokenSource.Token.IsCancellationRequested) { return; }

                if (PlanarMqttClient.Instance.IsConnected)
                {
                    logger.LogInformation("Success to ping Planar server ({Hostname}:{Port})", properties.PlanarHostname, properties.PlanarPort);
                    return;
                }

                if (count < 3)
                {
                    await ExecutePing(properties, logger, count + 1);
                    return;
                }

                logger.LogWarning("Failed to ping Planar server ({Hostname}:{Port}). Will retry in 15 minutes", properties.PlanarHostname, properties.PlanarPort);
            }
            catch (Exception ex)
            {
                if (_mainCancellationTokenSource.Token.IsCancellationRequested) { return; }

                if (count < 3)
                {
                    await ExecutePing(properties, logger, count + 1);
                    return;
                }

                logger.LogWarning(ex, "Failed to ping Planar server ({Hostname}:{Port}). Will retry in 15 minutes", properties.PlanarHostname, properties.PlanarPort);
            }
        }

        private static BaseJob GetInstance(Type jobType) => Activator.CreateInstance(jobType) as BaseJob ??
                throw new InvalidOperationException($"Failed to create an instance of {jobType?.Name}");
    }
}