using CommonJob;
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

    public async Task GetRunningLog(string instanceId, CancellationToken cancellationToken)
    {
        var httpContext = ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        if (httpContext.HttpContext == null) { return; }

        var context = new CommonSseContext(httpContext.HttpContext);
        await GetRunningLog(instanceId, context, cancellationToken);
    }

    public async Task GetRunningLog(string instanceId, CommonSseContext context, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_fireInstanceId)) { return; }
        await ValidateRunning(instanceId);

        lock (_runningInstanceIds)
        {
            if (_runningInstanceIds.Contains(instanceId))
            {
                throw new RestValidationException("instanceId", "action is already running with the same instance id");
            }

            _runningInstanceIds.Add(instanceId);
        }

        JobLogBroker.InterceptingLogMessage += LogJobBroker_InterceptingLogMessage;
        PlanarBrokerService.InterceptingMessage += PlanarBrokerService_InterceptingMessage;
        try
        {
            await GetRunningLogInner(instanceId, context, cancellationToken);
        }
        finally
        {
            JobLogBroker.InterceptingLogMessage -= LogJobBroker_InterceptingLogMessage;
            PlanarBrokerService.InterceptingMessage -= PlanarBrokerService_InterceptingMessage;
            _runningInstanceIds.Remove(instanceId);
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

    private async Task GetRunningLogInner(string instanceId, CommonSseContext context, CancellationToken cancellationToken)
    {
        _fireInstanceId = instanceId;

        context.Initialize();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_sseTimeout);
        cts.Token.Register(() => _autoResetEvent.Set());

        // write (up to 50) past logs from queue
        await PrintLogQueueHistory(context, cts);

        // write live logs
        while (!cts.IsCancellationRequested)
        {
            var signal = _autoResetEvent.WaitOne(_sseTimeout);
            if (_finish) { break; }
            if (!signal) { break; } // timeout
            await PrintLogQueueLive(context, cts);
        }
    }

    private async Task PrintLogQueueHistory(CommonSseContext context, CancellationTokenSource cts)
    {
        // write (up to 50) past logs from queue
        var log = LogQueueFactory.Instance.PeekNewestLog(_fireInstanceId);
        foreach (var item in log)
        {
            if (cts.IsCancellationRequested) { break; }
            if (log == null) { continue; }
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

    private async Task ValidateRunning(string instanceId)
    {
        var scheduler = await GetScheduler();
        var localRunnings = await scheduler.QueryFireInstances(new FireInstanceQuery { Take = PagedQuery.All });
        if (!localRunnings.Items.Any(x => x.FireInstanceId == instanceId))
        {
            throw new RestNotFoundException();
        }
    }
}