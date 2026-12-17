using CommonJob;
using FluentValidation;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Service.General;
using Quartz;

namespace Planar;

public class SequenceJobConcurrent(
    ILogger<SequenceJobConcurrent> logger,
    IJobPropertyDataLayer dataLayer,
    IJobHistoryPersistenceDataLayer historyDal,
    JobMonitorUtil jobMonitorUtil,
    IClusterUtil clusterUtil,
    IValidator<SequenceJobProperties> validator) : SequenceJob(logger, dataLayer, historyDal, jobMonitorUtil, clusterUtil, validator)
{
}