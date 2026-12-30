using CommonJob;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Service.General;
using Quartz;

namespace Planar;

[DisallowConcurrentExecution]
[PersistJobDataAfterExecution]
public class SqlTableReportJobNoConcurrent(
    ILogger<SqlTableReportJobNoConcurrent> logger,
    IJobPropertyDataLayer dataLayer,
    IJobHistoryPersistenceDataLayer historyDal,
    IGroupDataLayer groupData,
    Lazy<IJobResourceDataLayer> resourceDal,
    JobMonitorUtil jobMonitorUtil,
    IClusterUtil clusterUtil) : SqlTableReportJob(logger, dataLayer, historyDal, groupData, resourceDal, jobMonitorUtil, clusterUtil)
{
}