using CommonJob;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Service.General;

namespace Planar;

public class SqlTableReportJobConcurrent(
    ILogger<SqlTableReportJobConcurrent> logger,
    IJobPropertyDataLayer dataLayer,
    IGroupDataLayer groupData,
    IJobHistoryPersistenceDataLayer historyDal,
    Lazy<IJobResourceDataLayer> resourceDal,
    JobMonitorUtil jobMonitorUtil,
    IClusterUtil clusterUtil) : SqlTableReportJob(logger, dataLayer, historyDal, groupData, resourceDal, jobMonitorUtil, clusterUtil)
{
}