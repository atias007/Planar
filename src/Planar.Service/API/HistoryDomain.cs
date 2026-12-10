using Planar.API.Common.Entities;
using Planar.Common;
using Planar.Hooks.General;
using Planar.Service.API.Helpers;
using Planar.Service.Data;
using Planar.Service.Exceptions;
using Planar.Service.General;
using Planar.Service.MapperProfiles;
using Planar.Service.Model;
using Quartz;
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Planar.Service.API;

public class HistoryDomain(IServiceProvider serviceProvider) : BaseLazyBL<HistoryDomain, IHistoryData>(serviceProvider)
{
    #region OData

    public IQueryable<JobInstanceLog> GetHistoryData()
    {
        return DataLayer.GetHistoryData();
    }

    public IQueryable<JobInstanceLog> GetHistory(long key)
    {
        var history = DataLayer.GetHistory(key);
        return history;
    }

    #endregion OData

    public async Task<PagingResponse<JobInstanceLogRow>> GetHistory(GetHistoryRequest request)
    {
        var query = DataLayer.GetHistory(request);
        var data = await query.ProjectToWithPagingAsync<JobInstanceLog, JobInstanceLogRow>(Mapper, request);
        var result = new PagingResponse<JobInstanceLogRow>(data);
        return result;
    }

    public async Task<PagingResponse<HistorySummary>> GetHistorySummary(GetSummaryRequest request, CancellationToken cancellationToken)
    {
        request.SetPagingDefaults();
        var data = await DataLayer.GetHistorySummary(request, cancellationToken);
        var items = data.Item1?.ToList() ?? [];
        var result = new PagingResponse<HistorySummary>(request, items, data.Item2);

        // fill author
        if (items.Count == 0) { return result; }

        var scheduler = await GetScheduler(cancellationToken);
        var jobs = await scheduler.GetJobKeys(GroupMatcher<JobKey>.AnyGroup(), cancellationToken);
        foreach (var item in items)
        {
            if (!string.IsNullOrWhiteSpace(item.Author)) { continue; }
            var key = jobs.FirstOrDefault(j => j.Name == item.JobName && j.Group == item.JobGroup);
            if (key == null) { continue; }
            var job = await scheduler.GetJobDetail(key, cancellationToken);
            if (job == null) { continue; }
            item.Author = JobHelper.GetJobAuthor(job) ?? string.Empty;
        }

        return result;
    }

    public async Task<JobInstanceLog> GetHistoryById(long id)
    {
        var data = await DataLayer.GetHistoryById(id);
        var result = ValidateExistingEntity(data, "history");
        FixJobInstanceLogTextLength(result);
        return result;
    }

    private static void FixJobInstanceLogTextLength(JobInstanceLog log)
    {
        // === fix bug cause save \r\n in database ===
        log.Data = log.Data?.Trim();

        if (log.Data?.Length > JobHistory.DataMaximumLength)
        {
            log.Data = log.Data[0..JobHistory.DataMaximumLength] + $"\r\n…\r\n('data' property return only top {JobHistory.DataMaximumLength:N0} characters)";
        }

        if (log.Exception?.Length > JobHistory.LogMaximumLength)
        {
            log.Exception = log.Exception[0..JobHistory.LogMaximumLength] + $"\r\n…\r\n('exception' property return only top {JobHistory.LogMaximumLength:N0} characters)";
        }

        if (log.Log?.Length > JobHistory.LogMaximumLength)
        {
            log.Log = log.Log[0..JobHistory.LogMaximumLength] + $"\r\n…\r\n('log' property return only top {JobHistory.LogMaximumLength:N0} characters)";
        }
    }

    public async Task<int> GetHistoryStatusById(long id)
    {
        try
        {
            return await DataLayer.GetHistoryStatusById(id);
        }
        catch (InvalidOperationException)
        {
            throw new RestNotFoundException($"history id {id} could not be found");
        }
    }

    public async Task<JobInstanceLog> GetHistoryByInstanceId(string instanceid)
    {
        var data = await DataLayer.GetHistoryByInstanceId(instanceid);
        var result = ValidateExistingEntity(data, "history");
        FixJobInstanceLogTextLength(result);
        return result;
    }

    public async Task<long> GetHistoryIdByInstanceId(string instanceid)
    {
        var data = await DataLayer.GetHistoryIdByInstanceId(instanceid);
        var result = ValidateExistingLong(data, "history");
        return result;
    }

    public async Task<Stream> GetHistoryDataById(long id)
    {
        using var reader = await DataLayer.GetHistoryDataById(id);
        if (!await reader.ReadAsync())
        {
            throw new RestNotFoundException($"history with id {id} not found");
        }

        var result = await reader.GetStreamFromText(0);
        return result;
    }

    public async Task<Stream> GetHistoryDataByInstanceId(string instanceid)
    {
        using var reader = await DataLayer.GetHistoryDataByInstanceId(instanceid);
        if (!await reader.ReadAsync())
        {
            throw new RestNotFoundException($"history with instance id {instanceid} not found");
        }

        var result = await reader.GetStreamFromText(0);
        return result;
    }

    public async Task<Stream> GetHistoryLogById(long id)
    {
        using var reader = await DataLayer.GetHistoryLogById(id);
        if (!await reader.ReadAsync())
        {
            throw new RestNotFoundException($"history with id {id} not found");
        }

        var result = await reader.GetStreamFromText(0);
        return result;
    }

    public async Task<Stream> GetHistoryLogByInstanceId(string instanceid)
    {
        using var reader = await DataLayer.GetHistoryLogByInstanceId(instanceid);
        if (!await reader.ReadAsync())
        {
            throw new RestNotFoundException($"history with instance id {instanceid} not found");
        }

        var result = await reader.GetStreamFromText(0);
        return result;
    }

    public async Task<Stream> GetHistoryExceptionById(long id)
    {
        using var reader = await DataLayer.GetHistoryExceptionById(id);

        if (!await reader.ReadAsync())
        {
            throw new RestNotFoundException($"history with id {id} not found");
        }

        var result = await reader.GetStreamFromText(0);
        return result;
    }

    public async Task<Stream> GetHistoryExceptionByInstanceId(string instanceid)
    {
        using var reader = await DataLayer.GetHistoryExceptionByInstanceId(instanceid);

        if (!await reader.ReadAsync())
        {
            throw new RestNotFoundException($"history with instanceid id {instanceid} not found");
        }

        var result = await reader.GetStreamFromText(0);
        return result;
    }

    public async Task<PagingResponse<JobLastRun>> GetLastHistoryCallForJob(GetLastHistoryCallForJobRequest request, CancellationToken cancellationToken)
    {
        request.SetPagingDefaults();
        request.LastDays ??= 365;
        if (request.JobId.HasValue())
        {
            request.JobId = await JobKeyHelper.GetJobId(request.JobId);
        }
        var last = await DataLayer.GetLastHistoryCallForJob(request, cancellationToken);

        var mapper = new JobLastRunMapper();
        var data = last.Data?.Select(mapper.MapJobLastRun).ToList() ?? [];
        var result = new PagingResponse<JobLastRun>(request, data, last.TotalRows);
        return result;
    }

    public async Task<CounterResponse> GetHistoryCounter(CounterRequest request)
    {
        var result = new CounterResponse();
        var data = await DataLayer.GetHistoryCounter(request);
        var list = new List<StatisticsCountItem>
        {
            new() { Label = nameof(data.Running), Count = data?.Running ?? 0 },
            new() { Label = nameof(data.Success), Count = data?.Success ?? 0},
            new() { Label = nameof(data.Fail), Count = data ?.Fail ?? 0 }
        };
        result.Counter = list;
        return result;
    }
}