using CommonJob;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Service.General;
using Quartz;

namespace Planar;

public class ProcessJobConcurrent(
    ILogger<ProcessJobConcurrent> logger,
    IJobPropertyDataLayer dataLayer,
    IJobHistoryPersistenceDataLayer historyDal,
    JobMonitorUtil jobMonitorUtil,
    IClusterUtil clusterUtil
        ) : ProcessJob(logger, dataLayer, historyDal, jobMonitorUtil, clusterUtil)
{
}