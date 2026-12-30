using CommonJob;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Service.General;
using Quartz;
using System;

namespace Planar;

[DisallowConcurrentExecution]
[PersistJobDataAfterExecution]
public class PlanarJobNoConcurrent(
    ILogger<PlanarJobNoConcurrent> logger,
    IJobPropertyDataLayer dataLayer,
    IJobHistoryPersistenceDataLayer historyDal,
    JobMonitorUtil jobMonitorUtil,
    IClusterUtil clusterUtil,
    IServiceProvider serviceProvider) : PlanarJob(logger, dataLayer, historyDal, jobMonitorUtil, clusterUtil, serviceProvider)
{
}