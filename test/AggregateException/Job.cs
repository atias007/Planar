using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Job;

namespace AggregateException;

internal class Job : BaseJob
{
    public override void Configure(IConfigurationBuilder configurationBuilder, IJobExecutionContext context)
    {
    }

    public override async ValueTask ExecuteJob(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        await SetEffectedRowsAsync(199);
        return;
        for (int i = 0; i < 10; i++)
        {
            Logger.LogInformation("AggregateException: step {Iteration}", i);
            await Task.Delay(2_000, cancellationToken);

            var ex = new InvalidProgramException($"Invalid program exception {i}");
            await AddAggregateExceptionAsync(ex, 60);

            await IncreaseEffectedRowsAsync();
            await UpdateProgressAsync(i + 1, 10);
        }

        CheckAggregateException();
    }

    public override void RegisterServices(IConfiguration configuration, IServiceCollection services, IJobExecutionContext context)
    {
    }
}