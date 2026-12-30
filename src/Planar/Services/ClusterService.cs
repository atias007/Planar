using CommonJob;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Service.API;
using Planar.Service.Exceptions;
using Planar.Service.General;
using Quartz;
using System.Linq;
using System.Threading.Tasks;

namespace Planar;

internal partial class ClusterService(IServiceScopeFactory serviceScopeFactory) : PlanarCluster.PlanarClusterBase
{
    private const string fid_not_found = "fire instance id not found";
    private readonly IServiceScopeFactory _serviceScopeFactory = serviceScopeFactory;

    // NEED CHECK
    public override async Task<Empty> ConfigFlush(Empty request, ServerCallContext context)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var configDomain = scope.ServiceProvider.GetService<ConfigDomain>();
        await configDomain.FlushInner(context.CancellationToken);
        return new Empty();
    }

    // NEED CHECK
    public override async Task<SequenceSignalEventResponse> SequenceSignalEvent(SequenceSignalEventRequest request, ServerCallContext context)
    {
        var jobKey = new JobKey(request.JobName, request.JobGroup);
        var @event = (SequenceJobStepEvent)request.SequenceJobStepEvent;
        var result = await SequenceManager.SignalEvent(jobKey, request.FireInstanceId, request.SequenceFireInstanceId, @event);
        var response = new SequenceSignalEventResponse { Result = result };
        return response;
    }

    // OK
    public override async Task<Empty> HealthCheck(Empty request, ServerCallContext context)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var logger = scope.ServiceProvider.GetService<ILogger<ClusterService>>();
        var schedulerUtil = scope.ServiceProvider.GetService<SchedulerUtil>();
        await schedulerUtil.HealthCheck(logger);
        return new Empty();
    }

    // OK
    public override async Task<Empty> StopScheduler(Empty request, ServerCallContext context)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var schedulerUtil = scope.ServiceProvider.GetService<SchedulerUtil>();
        await schedulerUtil.Stop(context.CancellationToken);
        return new Empty();
    }

    // OK
    public override async Task<Empty> StartScheduler(Empty request, ServerCallContext context)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var schedulerUtil = scope.ServiceProvider.GetService<SchedulerUtil>();
        await schedulerUtil.Start(context.CancellationToken);
        return new Empty();
    }

    // OK
    public override async Task<IsJobAssestsExistReply> IsJobFileExist(IsJobAssestsExistRequest request, ServerCallContext context)
    {
        var result = new IsJobAssestsExistReply
        {
            Exists = ServiceUtil.IsFileExists(request.Filename),
        };

        return await Task.FromResult(result);
    }

    // OK
    public async override Task GetRunningLogSse(GetRunningJobRequest request, IServerStreamWriter<GetRunningJobsLogReply> responseStream, ServerCallContext context)
    {
        try
        {
            await using var scope = _serviceScopeFactory.CreateAsyncScope();
            var jobDomainSse = scope.ServiceProvider.GetRequiredService<JobDomainSse>();

            var sse_context = new CommonSseContext(responseStream);
            await jobDomainSse.GetRunningLogSse(request.InstanceId, sse_context, context.CancellationToken);
        }
        catch (RestValidationException validationEx)
        {
            context.Status = new Status(StatusCode.InvalidArgument, validationEx.Message);
        }
        catch (RestNotFoundException)
        {
            context.Status = new Status(StatusCode.NotFound, fid_not_found);
        }
    }

    public override Task<GetRunningJobsLogHistoryReply> GetRunningLogHistory(GetRunningJobRequest request, ServerCallContext context)
    {
        if (!LogQueueFactory.Instance.LogExists(request.InstanceId))
        {
            context.Status = new Status(StatusCode.NotFound, fid_not_found);
        }

        var log = LogQueueFactory.Instance.PeekNewestLog(request.InstanceId);
        var items = log.Select(l => new GetRunningJobsLogReply { Text = l });
        var reply = new GetRunningJobsLogHistoryReply();
        reply.Logs.AddRange(items);
        return Task.FromResult(reply);
    }

    public async override Task GetRunningException(GetRunningJobRequest request, IServerStreamWriter<GetRunningJobsLogReply> responseStream, ServerCallContext context)
    {
        if (!LogQueueFactory.Instance.LogExists(request.InstanceId))
        {
            context.Status = new Status(StatusCode.NotFound, fid_not_found);
        }

        var log = LogQueueFactory.Instance.GetLogStream(request.InstanceId, context.CancellationToken);
        await foreach (var l in log)
        {
            var reply = new GetRunningJobsLogReply { Text = l };
            await responseStream.WriteAsync(reply, context.CancellationToken);
        }
    }

    public async override Task GetRunningLog(GetRunningJobRequest request, IServerStreamWriter<GetRunningJobsLogReply> responseStream, ServerCallContext context)
    {
        if (!LogQueueFactory.Instance.LogExists(request.InstanceId))
        {
            context.Status = new Status(StatusCode.NotFound, fid_not_found);
        }

        var log = LogQueueFactory.Instance.GetExceptionStream(request.InstanceId, context.CancellationToken);
        await foreach (var l in log)
        {
            var reply = new GetRunningJobsLogReply { Text = l };
            await responseStream.WriteAsync(reply, context.CancellationToken);
        }
    }

    public override async Task<Empty> ReloadMonitor(Empty request, ServerCallContext context)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var monitorDomain = scope.ServiceProvider.GetService<MonitorDomain>();
        await monitorDomain.ReloadHooks(clusterReload: false);
        return new Empty();
    }

    public override async Task<Empty> ReloadMonitorActions(Empty request, ServerCallContext context)
    {
        using var scope = _serviceScopeFactory.CreateScope();
        var monitorDomain = scope.ServiceProvider.GetService<MonitorDomain>();
        await monitorDomain.SetMonitorActionsCache(clusterReload: false);
        return new Empty();
    }

    ////private static string SafeString(string value)
    ////{
    ////    if (value == null) { return string.Empty; }
    ////    return value;
    ////}

    ////private static Timestamp GetTimeStamp(DateTime date)
    ////{
    ////    if (date == default) { return default; }
    ////    var offset = new DateTimeOffset(date);
    ////    var timestamp = Timestamp.FromDateTimeOffset(offset);
    ////    return timestamp;
    ////}

    ////private static Timestamp GetTimeStamp(DateTime? date)
    ////{
    ////    if (date == null) { return default; }
    ////    if (date.Value == DateTime.MinValue) { return default; }
    ////    var offset = new DateTimeOffset(date.Value);
    ////    var timestamp = Timestamp.FromDateTimeOffset(offset);
    ////    return timestamp;
    ////}
}