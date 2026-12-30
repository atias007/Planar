using CommonJob;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Service.General;
using Quartz;

namespace Planar;

[DisallowConcurrentExecution]
[PersistJobDataAfterExecution]
public class SqlJobNoConcurrent(
    ILogger<SqlJobNoConcurrent> logger,
    IJobPropertyDataLayer dataLayer,
    IJobHistoryPersistenceDataLayer historyDal,
    Lazy<IJobResourceDataLayer> resourceDal,
    JobMonitorUtil jobMonitorUtil,
    IClusterUtil clusterUtil) : SqlJob(logger, dataLayer, historyDal, resourceDal, jobMonitorUtil, clusterUtil)
{
}