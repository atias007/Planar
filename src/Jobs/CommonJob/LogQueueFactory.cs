using Planar;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CommonJob;

public class LogQueueFactory
{
    private static readonly LogQueueFactory _logQueueFactory = new();
    private readonly Lock Locker = new();
    private readonly ConcurrentDictionary<string, LimitQueue> LogQueues = [];
    private readonly ConcurrentDictionary<string, LimitQueue> ExceptionQueues = [];

    private LogQueueFactory()
    {
        _ = ClearOldQueues();
    }

    private async Task ClearOldQueues()
    {
        var _timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        var createdLimit = TimeSpan.FromHours(24);
        var updateLimit = TimeSpan.FromHours(1);

        while (await _timer.WaitForNextTickAsync())
        {
            var referenceCreated = DateTime.UtcNow.Subtract(createdLimit);
            var referenceUpdated = DateTime.UtcNow.Subtract(updateLimit);
            foreach (var lq in LogQueues)
            {
                if (lq.Value.Created <= referenceCreated && lq.Value.Updated <= referenceUpdated)
                {
                    LogQueues.TryRemove(lq.Key, out _);
                }
            }

            foreach (var lq in ExceptionQueues)
            {
                if (lq.Value.Created <= referenceCreated && lq.Value.Updated <= referenceUpdated)
                {
                    ExceptionQueues.TryRemove(lq.Key, out _);
                }
            }
        }
    }

    public static LogQueueFactory Instance => _logQueueFactory;

    public void Clear(string fireInstanceId)
    {
        LogQueues.TryRemove(fireInstanceId, out _);
        ExceptionQueues.TryRemove(fireInstanceId, out _);
    }

    public IEnumerable<string> PeekNewestLog(string fireInstanceId, int count = 50)
    {
        var queue = GetLogQueue(fireInstanceId);
        var window = new Queue<string>(count);
        foreach (var item in queue)            // enumeration doesn't remove items
        {
            if (window.Count == count) { window.Dequeue(); }
            window.Enqueue(item);
        }

        var result = window.ToList();
        return result;
    }

    public bool LogExists(string fireInstanceId)
    {
        return LogQueues.ContainsKey(fireInstanceId);
    }

    public bool ExceptionExists(string fireInstanceId)
    {
        return ExceptionQueues.ContainsKey(fireInstanceId);
    }

    public string GetLogText(string fireInstanceId)
    {
        var queue = GetLogQueue(fireInstanceId);
        var sb = new StringBuilder(queue.Count);
        foreach (var text in queue)
        {
            sb.AppendLine(text);
        }

        return sb.ToString();
    }

    public async IAsyncEnumerable<string> GetLogStream(string fireInstanceId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var queue = GetLogQueue(fireInstanceId);
        foreach (var text in queue)
        {
            if (cancellationToken.IsCancellationRequested) { yield break; }
            yield return text;
        }
    }

    public async IAsyncEnumerable<string> GetExceptionStream(string fireInstanceId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var queue = GetExceptionQueue(fireInstanceId);
        foreach (var text in queue)
        {
            if (cancellationToken.IsCancellationRequested) { yield break; }
            yield return text;
        }
    }

    public string GetExceptionText(string fireInstanceId)
    {
        var queue = GetExceptionQueue(fireInstanceId);
        var sb = new StringBuilder(queue.Count);
        foreach (var text in queue)
        {
            sb.AppendLine(text);
        }

        return sb.ToString();
    }

    ////public string GetExceptionsText(string fireInstanceId)
    ////{
    ////    var queue = GetExceptionQueue(fireInstanceId);

    ////    var exceptions = queue.ToList();
    ////    if (exceptions == null || exceptions.Count == 0)
    ////    {
    ////        return string.Empty;
    ////    }

    ////    if (exceptions.Count == 1)
    ////    {
    ////        return exceptions[0] ?? string.Empty;
    ////    }

    ////    var separator = string.Empty.PadLeft(80, '-');
    ////    var sb = new StringBuilder();
    ////    sb.AppendLine($"There is {exceptions.Count} aggregate exception");
    ////    exceptions.ForEach(e => sb.AppendLine($"  - {e.Message}"));
    ////    sb.AppendLine(separator);
    ////    exceptions.ForEach(e =>
    ////    {
    ////        sb.AppendLine(e);
    ////        sb.AppendLine(separator);
    ////    });

    ////    return sb.ToString();
    ////}

    public bool EnqueueLog(string fireInstanceId, string log)
    {
        var queue = GetLogQueue(fireInstanceId);
        queue.Enqueue(log);
        return !queue.OverLimit;
    }

    public bool EnqueueException(string fireInstanceId, ExceptionDto ex)
    {
        if (ex.ExceptionText == null) { return true; }
        var queue = GetExceptionQueue(fireInstanceId);
        queue.Enqueue(ex.ExceptionText);
        return !queue.OverLimit;
    }

    private LimitQueue GetLogQueue(string key)
    {
        if (LogQueues.TryGetValue(key, out var queue)) { return queue; }
        lock (Locker)
        {
            if (LogQueues.TryGetValue(key, out queue)) { return queue; }

            queue = new LimitQueue("log");
            LogQueues.TryAdd(key, queue);
            return queue;
        }
    }

    private LimitQueue GetExceptionQueue(string key)
    {
        if (ExceptionQueues.TryGetValue(key, out var queue)) { return queue; }
        lock (Locker)
        {
            if (ExceptionQueues.TryGetValue(key, out queue)) { return queue; }

            queue = new LimitQueue("exception");
            ExceptionQueues.TryAdd(key, queue);
            return queue;
        }
    }
}