using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Planar.Job;
using Planar.Job.Attributes;

namespace CircuitBreakerTester
{
    internal class Job : BaseJob
    {
        [JobData]
        public int? Counter { get; set; }

        public override void Configure(IConfigurationBuilder configurationBuilder, IJobExecutionContext context)
        {
        }

        public override async ValueTask ExecuteJob(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            Counter = Counter.GetValueOrDefault() + 1;
            if (Counter % 7 != 0)
            {
                throw new Exception("Counter is not divisible by 7");
            }
        }

        public override void RegisterServices(IConfiguration configuration, IServiceCollection services, IJobExecutionContext context)
        {
        }
    }
}