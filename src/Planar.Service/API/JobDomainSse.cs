using CommonJob;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Planar.Common;
using Planar.Service.Exceptions;
using Planar.Service.General;
using Quartz;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.API;

public class JobDomainSse(IServiceProvider serviceProvider) : BaseBL<JobDomainSse>(serviceProvider)
{
    private string _fireInstanceId = string.Empty;
    private bool _finish;
    private readonly AutoResetEvent _autoResetEvent = new(false);
    private readonly ConcurrentQueue<LogEntity> _logQueue = new();
    private static readonly HashSet<string> _runningInstanceIds = [];
    private static readonly TimeSpan _sseTimeout = TimeSpan.FromMinutes(5);

    public async Task GetRunningLogSse(string instanceId, CancellationToken cancellationToken)
    {
        var httpContext = ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        if (httpContext.HttpContext == null) { return; }

        var context = new CommonSseContext(httpContext.HttpContext);
        await GetRunningLogSse(instanceId, context, cancellationToken);
    }

    public async Task GetRunningLogSse(string instanceId, CommonSseContext context, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_fireInstanceId)) { return; }
        var localRunning = await ValidateRunning(instanceId);

        lock (_runningInstanceIds)
        {
            if (_runningInstanceIds.Contains(instanceId))
            {
                throw new RestValidationException("instanceId", "action is already running with the same instance id");
            }

            _runningInstanceIds.Add(instanceId);
        }

        if (localRunning)
        {
            JobLogBroker.InterceptingLogMessage += LogJobBroker_InterceptingLogMessage;
            PlanarBrokerService.InterceptingMessage += PlanarBrokerService_InterceptingMessage;
        }

        try
        {
            await GetRunningLogSseInner(instanceId, context, localRunning, cancellationToken);
        }
        finally
        {
            if (localRunning)
            {
                JobLogBroker.InterceptingLogMessage -= LogJobBroker_InterceptingLogMessage;
                PlanarBrokerService.InterceptingMessage -= PlanarBrokerService_InterceptingMessage;
            }

            _runningInstanceIds.Remove(instanceId);
            _logQueue.Clear();
        }
    }

    private void PlanarBrokerService_InterceptingMessage(object? sender, InterceptMessageEventArgs e)
    {
        // for graceful finish sse
        if (e.MonitorEvent != MonitorEvents.ExecutionEnd) { return; }
        if (e.ExecutionContext.FireInstanceId != _fireInstanceId) { return; }
        _finish = true;
        _autoResetEvent.Set();
    }

    private async Task GetRunningLogSseInner(string instanceId, CommonSseContext context, bool localRunning, CancellationToken cancellationToken)
    {
        _fireInstanceId = instanceId;

        context.Initialize();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_sseTimeout);
        cts.Token.Register(() => _autoResetEvent.Set());

        // write (up to 50) past logs from queue
        if (localRunning)
        {
            await PrintLocalLogQueueHistory(context, cts);
        }
        else
        {
            await PrintRemoteLogQueueHistory(context, cts);
        }

        // write live logs
        if (localRunning)
        {
            await PrintLocalLiveLog(context, cts);
        }
        else
        {
            await PrintRemoteLiveLog(context, cts);
        }

        await context.Flush();
    }

    private async Task PrintRemoteLiveLog(CommonSseContext context, CancellationTokenSource cts)
    {
        if (!AppSettings.Cluster.Clustering) { return; }
        var reply = await ClusterUtil.GetRunningLogSse(_fireInstanceId) ?? throw new RestNotFoundException($"instanceId {_fireInstanceId} was not found");
        await foreach (var response in reply.ReadAllAsync(cts.Token))
        {
            if (cts.IsCancellationRequested) { break; }
            if (response?.Text == null) { continue; }
            await context.WriteResponse(response.Text, cts.Token);
        }
    }

    private async Task PrintLocalLiveLog(CommonSseContext context, CancellationTokenSource cts)
    {
        while (!cts.IsCancellationRequested)
        {
            var signal = _autoResetEvent.WaitOne(_sseTimeout);
            if (_finish) { break; }
            if (!signal) { break; } // timeout
            await PrintLogQueueLive(context, cts);
        }
    }

    private async Task PrintLocalLogQueueHistory(CommonSseContext context, CancellationTokenSource cts)
    {
        // write (up to 50) past logs from queue
        var log = LogQueueFactory.Instance.PeekNewestLog(_fireInstanceId);
        foreach (var item in log)
        {
            if (cts.IsCancellationRequested) { break; }
            if (item == null) { continue; }
            await context.WriteResponse(item, cts.Token);
        }
    }

    private async Task PrintRemoteLogQueueHistory(CommonSseContext context, CancellationTokenSource cts)
    {
        // write (up to 50) past logs from queue
        if (!AppSettings.Cluster.Clustering) { return; }
        var reply = await ClusterUtil.GetRunningLogHistory(_fireInstanceId) ?? throw new RestNotFoundException($"instanceId {_fireInstanceId} was not found");
        foreach (var item in reply)
        {
            if (cts.IsCancellationRequested) { break; }
            if (item == null) { continue; }
            await context.WriteResponse(item, cts.Token);
        }
    }

    private async Task PrintLogQueueLive(CommonSseContext context, CancellationTokenSource cts)
    {
        while (_logQueue.TryDequeue(out var item))
        {
            if (cts.IsCancellationRequested) { break; }
            if (item == null) { continue; }
            await context.WriteResponse(item.ToString(), cts.Token);
        }
    }

    private void LogJobBroker_InterceptingLogMessage(object? sender, LogEntityEventArgs e)
    {
        if (e.FireInstanceId != _fireInstanceId) { return; }
        _logQueue.Enqueue(e.Log);
        _autoResetEvent.Set();
    }

    private async Task<bool> ValidateRunning(string instanceId)
    {
        var scheduler = await GetScheduler();
        var running = await scheduler.QueryFireInstances(new FireInstanceQuery { Take = PagedQuery.All });
        var fod = running.Items.FirstOrDefault(x => string.Equals(x.FireInstanceId, instanceId, StringComparison.OrdinalIgnoreCase));
        if (fod == null)
        {
            throw new RestNotFoundException();
        }

        return fod.SchedulerInstanceId == scheduler.SchedulerInstanceId;
    }
}