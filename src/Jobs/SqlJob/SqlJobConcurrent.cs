using CommonJob;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Service.General;

namespace Planar;

public class SqlJobConcurrent(
    ILogger<SqlJobConcurrent> logger,
    IJobPropertyDataLayer dataLayer,
    IJobHistoryPersistenceDataLayer historyDal,
    Lazy<IJobResourceDataLayer> resourceDal,
    JobMonitorUtil jobMonitorUtil,
    IClusterUtil clusterUtil) : SqlJob(logger, dataLayer, historyDal, resourceDal, jobMonitorUtil, clusterUtil)
{
}