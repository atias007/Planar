using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.Common;
using Planar.Common.Exceptions;
using Planar.Service.Data;
using Polly;
using Polly.Retry;
using Quartz;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Twilio.Http;
using ClusterNode = Planar.Service.Model.ClusterNode;

namespace Planar.Service.General;

public class ClusterUtil(IServiceScopeFactory serviceScope, ILogger<ClusterUtil> logger, SchedulerUtil schedulerUtil) : IClusterUtil
{
    private static readonly AsyncRetryPolicy _asyncRetry =
        Policy.Handle<RpcException>().
        WaitAndRetryAsync(3, i => TimeSpan.FromMilliseconds(100));

    ////private static readonly RetryPolicy _retry =
    ////    Policy.Handle<RpcException>().
    ////    WaitAndRetry(3, i => TimeSpan.FromMilliseconds(100));

    private readonly ILogger<ClusterUtil> _logger = logger;
    private readonly SchedulerUtil _schedulerUtil = schedulerUtil;

    private static ClusterNode GetCurrentClusterNode()
    {
        var cluster = new ClusterNode
        {
            Server = Environment.MachineName,
            Port = AppSettings.General.ApiPort,
        };

        return cluster;
    }

    private static DateTime GrpcDeadLine
    {
        get
        {
            return DateTime.UtcNow.AddSeconds(2);
        }
    }

    public async Task<IEnumerable<ClusterNode>> GetAllNodes(CancellationToken cancellationToken = default)
    {
        await using var scope = serviceScope.CreateAsyncScope();
        var dal = scope.ServiceProvider.GetRequiredService<IClusterData>();
        var tempNode = GetCurrentClusterNode();
        var result = await dal.GetClusterNodes(cancellationToken);
        var currentNode = result.Find(n => string.Equals(n.Server, tempNode.Server, StringComparison.CurrentCultureIgnoreCase) && n.Port == tempNode.Port);
        if (currentNode != null)
        {
            currentNode.IsCurrentNode = true;
        }

        return result;
    }

    public async Task ValidateJobFileExists(string filename, CancellationToken cancellationToken = default)
    {
        var nodes = await GetAllNodes(cancellationToken);
        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }

            try
            {
                var result = await _asyncRetry.ExecuteAsync(() => CallIsJobFileExistsService(node, filename));

                if (!result.Exists)
                {
                    throw new PlanarException($"filename {filename} does not exists. (node {Environment.MachineName})");
                }
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to validate job folder exists at remote cluster node {Server}:{Port}", node.Server, node.ClusterPort);
            }
        }
    }

    public async Task SequenceSignalEvent(JobKey stepJobKey, string fireInstanceId, string sequenceFireInstanceId, int eventId)
    {
        var nodes = await GetAllNodes();
        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }

            try
            {
                var result = await _asyncRetry.ExecuteAsync(() => CallSequenceSignalEvent(node, stepJobKey, fireInstanceId, sequenceFireInstanceId, eventId));
                if (result.Result) { break; }
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to validate job folder exists at remote cluster node {Server}:{Port}", node.Server, node.ClusterPort);
            }
        }
    }

    public async Task<IEnumerable<string>?> GetRunningLogHistory(string fireInstanceId)
    {
        var nodes = await GetAllNodes();
        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }

            try
            {
                var result = await _asyncRetry.ExecuteAsync(() => CallGetRunningLogHistory(node, fireInstanceId));
                if (result != null) { return result; }
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to validate job folder exists at remote cluster node {Server}:{Port}", node.Server, node.ClusterPort);
            }
        }

        return null;
    }

    public async Task HealthCheckWithUpdate(CancellationToken cancellationToken = default)
    {
        var nodes = await GetAllNodes(cancellationToken);
        await RegisterCurrentNodeIfNotExists(nodes, cancellationToken);

        foreach (var node in nodes)
        {
            if (node.IsCurrentNode)
            {
                await VerifyCurrentNode(node);
                continue;
            }

            try
            {
                await _asyncRetry.ExecuteAsync(() => CallHealthCheckService(node));
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to make health check to {Server}:{Port}", node.Server, node.ClusterPort);

                if (!node.LiveNode)
                {
                    _logger.LogError("remove node {Server}:{Port} from cluster due to health check failure", node.Server, node.ClusterPort);
                    using var scope = serviceScope.CreateScope();
                    var dal = scope.ServiceProvider.GetRequiredService<IClusterData>();
                    await dal.RemoveClusterNode(node);
                }
            }
        }
    }

    public static void ValidateClusterConflict(IEnumerable<ClusterNode> nodes)
    {
        // only if current node is not clustering
        // and there is active cluster in same database --> throw exception
        if (AppSettings.Cluster.Clustering) { return; }

        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }
            if (node.LiveNode)
            {
                throw new PlanarException("start up node fail. node {Server}:{Port} is not clustering but connected database contains live cluster nodes");
            }
        }
    }

    public async Task<bool> HealthCheck()
    {
        var nodes = await GetAllNodes();
        return await HealthCheck(nodes);
    }

    public async Task<bool> HealthCheck(IEnumerable<ClusterNode> nodes)
    {
        var result = true;

        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }

            try
            {
                await _asyncRetry.ExecuteAsync(() => CallHealthCheckService(node));
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to make health check to {Server}:{Port}", node.Server, node.ClusterPort);
                result = false;
            }
        }

        return result;
    }

    public async Task Join()
    {
        var currentNode = GetCurrentClusterNode();
        using var scope = serviceScope.CreateScope();
        var dal = scope.ServiceProvider.GetRequiredService<IClusterData>();
        var item = await dal.GetClusterNode(currentNode);
        if (item == null)
        {
            currentNode.ClusterPort = AppSettings.Cluster.Port;
            currentNode.JoinDate = DateTime.Now;
            currentNode.HealthCheckDate = DateTime.Now;
            currentNode.InstanceId = await _schedulerUtil.SchedulerInstanceId();
            currentNode.MaxConcurrency = AppSettings.General.MaxConcurrency;
            await dal.AddClusterNode(currentNode);
        }
        else
        {
            item.JoinDate = DateTime.Now;
            item.HealthCheckDate = DateTime.Now;
            item.InstanceId = await _schedulerUtil.SchedulerInstanceId();
            item.MaxConcurrency = AppSettings.General.MaxConcurrency;
            await dal.UpdateClusterNode(item);
        }
    }

    public async Task LoadMonitorHooks()
    {
        var nodes = await GetAllNodes();
        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }

            try
            {
                await _asyncRetry.ExecuteAsync(() => CallLoadMonitorHooksService(node));
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to load monitor hooks at remote cluster node {Server}:{Port}", node.Server, node.ClusterPort);
            }
        }
    }

    public async Task ReloadMonitorActionsAsync()
    {
        var nodes = await GetAllNodes();
        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }

            try
            {
                await _asyncRetry.ExecuteAsync(() => ReloadMonitorActionsAsync(node));
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to set monitor actions cache at remote cluster node {Server}:{Port}", node.Server, node.ClusterPort);
            }
        }
    }

    public async Task StopScheduler()
    {
        var nodes = await GetAllNodes();
        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }

            try
            {
                await _asyncRetry.ExecuteAsync(() => CallStopSchedulerService(node));
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to stop scheduler at remote cluster node {Server}:{Port}", node.Server, node.ClusterPort);
            }
        }
    }

    public async Task StartScheduler()
    {
        var nodes = await GetAllNodes();
        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }

            try
            {
                await _asyncRetry.ExecuteAsync(() => CallStartSchedulerService(node));
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to start scheduler at remote cluster node {Server}:{Port}", node.Server, node.ClusterPort);
            }
        }
    }

    public async Task ConfigFlush()
    {
        var nodes = await GetAllNodes();
        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }

            try
            {
                await _asyncRetry.ExecuteAsync(() => CallConfigFlush(node));
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to flush config at remote cluster node {Server}:{Port}", node.Server, node.ClusterPort);
            }
        }
    }

    public async Task<IAsyncStreamReader<GetRunningJobsLogReply>?> GetRunningLogSse(string instanceId)
    {
        var nodes = await GetAllNodes();

        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }

            try
            {
                var reader = CallGetRunningLogSse(node, instanceId);
                return reader;
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to get running logs sse for fire instance id {InstanceId} data at remote cluster node {Server}:{Port}", instanceId, node.Server, node.ClusterPort);
            }
        }

        return null;
    }

    public async Task<IAsyncStreamReader<GetRunningJobsLogReply>?> GetRunningLog(string instanceId)
    {
        var nodes = await GetAllNodes();

        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }

            try
            {
                var reader = CallGetRunningLogs(node, instanceId);
                if (reader != null) { return reader; }
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to get running logs for fire instance id {InstanceId} data at remote cluster node {Server}:{Port}", instanceId, node.Server, node.ClusterPort);
            }
        }

        return null;
    }

    public async Task<IAsyncStreamReader<GetRunningJobsLogReply>?> GetRunningException(string instanceId)
    {
        var nodes = await GetAllNodes();

        foreach (var node in nodes)
        {
            if (node.IsCurrentNode) { continue; }

            try
            {
                var reader = CallGetRunningException(node, instanceId);
                if (reader != null) { return reader; }
            }
            catch (RpcException ex)
            {
                _logger.LogError(ex, "fail to get running exceptions for fire instance id {InstanceId} data at remote cluster node {Server}:{Port}", instanceId, node.Server, node.ClusterPort);
            }
        }

        return null;
    }

    private static PlanarCluster.PlanarClusterClient GetClient(ClusterNode node)
    {
        const string schema = "http";
        var address = $"{schema}://{node.Server}:{node.ClusterPort}";
        var channel = GrpcChannel.ForAddress(address);
        var client = new PlanarCluster.PlanarClusterClient(channel);
        return client;
    }

    private async Task CallHealthCheckService(ClusterNode node)
    {
        var client = GetClient(node);
        await client.HealthCheckAsync(new Empty(), deadline: GrpcDeadLine);

        node.HealthCheckDate = DateTime.Now;
        using var scope = serviceScope.CreateScope();
        var dal = scope.ServiceProvider.GetRequiredService<IClusterData>();
        await dal.SaveChangesAsync();
    }

    private static async Task CallLoadMonitorHooksService(ClusterNode node)
    {
        var client = GetClient(node);
        await client.ReloadMonitorAsync(new Empty(), deadline: GrpcDeadLine);
    }

    private static async Task ReloadMonitorActionsAsync(ClusterNode node)
    {
        var client = GetClient(node);
        await client.ReloadMonitorActionsAsync(new Empty(), deadline: GrpcDeadLine);
    }

    private static async Task CallStopSchedulerService(ClusterNode node)
    {
        var client = GetClient(node);
        await client.StopSchedulerAsync(new Empty(), deadline: GrpcDeadLine);
    }

    private static async Task<IsJobAssestsExistReply> CallIsJobFileExistsService(ClusterNode node, string filename)
    {
        var client = GetClient(node);
        var request = new IsJobAssestsExistRequest { Filename = filename };
        var result = await client.IsJobFileExistAsync(request, deadline: GrpcDeadLine);
        return result;
    }

    private static async Task<SequenceSignalEventResponse> CallSequenceSignalEvent(ClusterNode node, JobKey stepJobKey, string fireInstanceId, string sequenceFireInstanceId, int eventId)
    {
        var client = GetClient(node);
        var request = new SequenceSignalEventRequest
        {
            FireInstanceId = fireInstanceId,
            JobGroup = stepJobKey.Group,
            JobName = stepJobKey.Name,
            SequenceFireInstanceId = sequenceFireInstanceId,
            SequenceJobStepEvent = eventId
        };

        var result = await client.SequenceSignalEventAsync(request, deadline: GrpcDeadLine);
        return result;
    }

    private static async Task CallStartSchedulerService(ClusterNode node)
    {
        var client = GetClient(node);
        await client.StartSchedulerAsync(new Empty(), deadline: GrpcDeadLine);
    }

    private static async Task CallConfigFlush(ClusterNode node)
    {
        var client = GetClient(node);
        await client.ConfigFlushAsync(new Empty(), deadline: GrpcDeadLine);
    }

    private static IAsyncStreamReader<GetRunningJobsLogReply> CallGetRunningLogSse(ClusterNode node, string instanceId)
    {
        var client = GetClient(node);
        var request = new GetRunningJobRequest { InstanceId = instanceId };
        var stream = client.GetRunningLogSse(request, deadline: GrpcDeadLine);
        return stream.ResponseStream;
    }

    private static async Task<IEnumerable<string>?> CallGetRunningLogHistory(ClusterNode node, string instanceId)
    {
        var client = GetClient(node);
        var request = new GetRunningJobRequest { InstanceId = instanceId };
        var reply = client.GetRunningLogHistoryAsync(request, deadline: GrpcDeadLine);
        var response = await reply.ResponseAsync;
        var status = reply.GetStatus();

        if (status.StatusCode == StatusCode.OK)
        {
            return null;
        }

        var logs = response.Logs.Select(l => l.Text);
        return logs;
    }

    private static IAsyncStreamReader<GetRunningJobsLogReply>? CallGetRunningLogs(ClusterNode node, string instanceId)
    {
        var client = GetClient(node);
        var request = new GetRunningJobRequest { InstanceId = instanceId };
        var stream = client.GetRunningLog(request, deadline: GrpcDeadLine);
        var status = stream.GetStatus();
        if (status.StatusCode == StatusCode.NotFound)
        {
            return null;
        }

        return stream.ResponseStream;
    }

    private static IAsyncStreamReader<GetRunningJobsLogReply>? CallGetRunningException(ClusterNode node, string instanceId)
    {
        var client = GetClient(node);
        var request = new GetRunningJobRequest { InstanceId = instanceId };

        var stream = client.GetRunningException(request, deadline: GrpcDeadLine);
        var status = stream.GetStatus();
        if (status.StatusCode == StatusCode.NotFound)
        {
            return null;
        }

        return stream.ResponseStream;
    }

    ////private static DateTime? ConvertTimeStamp(Timestamp stamp)
    ////{
    ////    if (stamp == null) { return null; }

    ////    var result = stamp.ToDateTimeOffset().DateTime;
    ////    if (result == default) { return null; }

    ////    return result;
    ////}

    ////private static DateTime ConvertTimeStamp2(Timestamp stamp)
    ////{
    ////    if (stamp == null) { return default; }

    ////    var result = stamp.ToDateTimeOffset().DateTime;

    ////    return result;
    ////}

    private async Task RegisterCurrentNodeIfNotExists(IEnumerable<ClusterNode> allNodes, CancellationToken cancellationToken)
    {
        if (!allNodes.Any(n => n.IsCurrentNode) && await _schedulerUtil.IsHealthyAsync(cancellationToken))
        {
            var currentNode = new ClusterNode
            {
                Server = Environment.MachineName,
                Port = AppSettings.General.ApiPort,
                ClusterPort = AppSettings.Cluster.Port,
                JoinDate = DateTime.Now,
                InstanceId = await _schedulerUtil.SchedulerInstanceId(cancellationToken),
                HealthCheckDate = DateTime.Now,
            };

            using var scope = serviceScope.CreateScope();
            var dal = scope.ServiceProvider.GetRequiredService<IClusterData>();
            await dal.AddClusterNode(currentNode);
        }
    }

    private async Task VerifyCurrentNode(ClusterNode node)
    {
        var instanceId = await _schedulerUtil.SchedulerInstanceId();
        if (node.InstanceId != instanceId)
        {
            node.InstanceId = instanceId;
            node.JoinDate = DateTime.Now;
        }

        if (node.ClusterPort != AppSettings.Cluster.Port)
        {
            node.ClusterPort = AppSettings.Cluster.Port;
        }

        node.HealthCheckDate = DateTime.Now;

        using var scope = serviceScope.CreateScope();
        var dal = scope.ServiceProvider.GetRequiredService<IClusterData>();
        await dal.SaveChangesAsync();
    }
}