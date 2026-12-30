using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Job;
using Planar.Job.Attributes;

namespace HelloWorldWithData
{
    internal class Job : BaseJob
    {
        [JobData]
        public int DurationSeconds { get; set; }

        public override void Configure(IConfigurationBuilder configurationBuilder, IJobExecutionContext context)
        {
            Version = new Version(1, 8, 4);
        }

        public override async ValueTask ExecuteJob(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            if (DurationSeconds == 0) { DurationSeconds = 5; }
            Logger.LogInformation("Start execute job: {Name}", context.JobDetails.Key.Name);
            Logger.LogInformation("DurationSeconds data: {DurationSeconds}", DurationSeconds);

            var isSpeed = context.JobDetails.JobDataMap.ContainsKey("Speed Running");
            if (isSpeed)
            {
                Logger.LogInformation("==>> Speed Running");
            }

            var delay = isSpeed ? 500 : 1000;

            SetEffectedRows(0);
            for (int i = 0; i < DurationSeconds; i++)
            {
                Logger.LogInformation("Hello world with data: step {Iteration}", i);
                await Task.Delay(delay, cancellationToken);
                UpdateProgress(i + 1, DurationSeconds);
                IncreaseEffectedRows();
            }

            DurationSeconds++;
        }

        public override void RegisterServices(IConfiguration configuration, IServiceCollection services, IJobExecutionContext context)
        {
        }
    }
}