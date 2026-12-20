using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Planar.Common;
using Planar.Service.Calendars;
using Planar.Service.Listeners;
using Quartz;
using System;

namespace Planar.Service;

public static class QuartzServiceConfiguration
{
    public static IServiceCollection AddQuartzService(this IServiceCollection services)
    {
        try
        {
            return AddQuartzServiceInner(services);
        }
        catch (Exception ex)
        {
            Console.WriteLine("Initialize: Fail to InitializeScheduler");
            Console.WriteLine(string.Empty.PadLeft(80, '-'));
            Console.WriteLine(ex.ToString());
            throw;
        }
    }

    private static IServiceCollection AddQuartzServiceInner(IServiceCollection services)
    {
        services.AddQuartz(q =>
        {
            q.ConfigureScheduler(opt =>
            {
                opt.InstanceName = AppSettings.General.ServiceName;
                opt.InstanceId = AppSettings.General.InstanceId;
            });

            q.UseDefaultThreadPool(tp =>
            {
                tp.MaxConcurrency = AppSettings.General.MaxConcurrency;
            });

            // convert time zones using converter that can handle Windows/Linux differences
            q.UseTimeZoneConverter();
            q.AddJobListener<LogJobListener>();
            q.AddJobListener<CircuitBreakerJobListener>();
            q.AddTriggerListener<RetryTriggerListener>();
            q.AddSchedulerListener<SchedulerListener>();

            var calendarOptions = new AddCalendarOptions { Replace = true, UpdateTriggers = false };
            q.AddCalendar(IsraelCalendar.Name, new IsraelCalendar(), calendarOptions);
            q.AddCalendar(DefaultCalendar.Name, new DefaultCalendar(), calendarOptions);
            foreach (var item in CalendarInfo.Items)
            {
                if (string.Equals(item.Key, IsraelCalendar.Name, StringComparison.OrdinalIgnoreCase)) { continue; }
                if (string.Equals(item.Key, DefaultCalendar.Name, StringComparison.OrdinalIgnoreCase)) { continue; }
                var cal = new GlobalCalendar { Name = item.Key, Key = item.Value };
                q.AddCalendar(item.Key, cal, calendarOptions);
            }

            q.UsePersistentStore(ps =>
            {
#if DEBUG
                ps.UseExecutionHistory();
#endif

                ps.UseNewtonsoftJsonSerializer(json =>
                {
                    json.AddCalendarSerializer(new DefaultCalendarSerializer());
                    json.AddCalendarSerializer(new IsraelCalendarSerializer());
                    json.AddCalendarSerializer(new GlobalCalendarSerializer());
                });

                ps.ConfigureStore(options =>
                {
                    options.ClusterObserver = AppSettings.Cluster.Clustering;
                    options.DoubleCheckLockMisfireHandler = true;
                    options.SchemaProvisioning = SchemaProvisioning.Validate;
                    options.DbRetryInterval = TimeSpan.FromSeconds(2);
                    options.StoreJobDataAsStrings = true;
                });

                if (AppSettings.Cluster.Clustering)
                {
                    ps.UseClustering(cluster =>
                    {
                        cluster.CheckinInterval = AppSettings.Cluster.CheckinInterval;
                        cluster.CheckinMisfireThreshold = AppSettings.Cluster.CheckinMisfireThreshold;
                        cluster.Enabled = true;
                    });
                }

                DbFactory.QuartzUsePersistentStore(ps);

                // this requires Quartz.Serialization.Json NuGet package
                ps.UseNewtonsoftJsonSerializer();
            });
        });

        // WaitForJobsToComplete is still capped by the host's shutdown timeout
        services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(120));

        services.AddQuartzHostedService(options =>
        {
            // when shutting down we want jobs to complete gracefully
            options.WaitForJobsToComplete = true;
            options.AwaitApplicationStarted = true;
            var delaySeconds = AppSettings.General.SchedulerStartupDelay;
            options.StartDelay = delaySeconds;
        });

        return services;
    }
}