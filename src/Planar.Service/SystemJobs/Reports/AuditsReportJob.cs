using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Service.Reports;
using Quartz;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.SystemJobs;

public sealed class AuditsReportJob(IServiceScopeFactory serviceScope, ILogger<AuditsReportJob> logger)
    : BaseReportJob<AuditsReportJob>(serviceScope, logger), IJob
{
    public static ReportNames ReportName => ReportNames.Audits;

    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        await SafeExecute<AuditsReport>(context, ReportName, cancellationToken);
    }
}