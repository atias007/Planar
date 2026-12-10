using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Service.Reports;
using Quartz;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.SystemJobs;

public sealed class PausedReportJob(IServiceScopeFactory serviceScope, ILogger<PausedReportJob> logger) :
    BaseReportJob<PausedReportJob>(serviceScope, logger), IJob
{
    public static ReportNames ReportName => ReportNames.Paused;

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        await SafeExecute<PausedJobsReport>(context, ReportName, cancellationToken);
    }
}