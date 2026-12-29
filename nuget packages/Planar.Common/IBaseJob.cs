using System;
using System.Threading.Tasks;

namespace Planar.Job
{
    public interface IBaseJob
    {
        IJobExecutionContext Context { get; }

        TimeSpan JobRunTime { get; }

        void AddAggregateException(Exception ex, int maxItems = 25);

        int ExceptionCount { get; }

        int? EffectedRows { get; }

        void IncreaseEffectedRows(int value = 1);

        void SetEffectedRows(int value);

        DateTime Now();

        Task PutJobDataAsync(string key, object value);

        Task PutTriggerDataAsync(string key, object value);

        Task RemoveJobDataAsync(string key);

        Task RemoveTriggerDataAsync(string key);

        Task ClearJobDataAsync();

        Task ClearTriggerDataAsync();

        void UpdateProgress(long current, long total);

        void UpdateProgress(byte value);

        void RaiseCustomEvent(CustomMonitorEvents customMonitorEvents, string message);

        Task InvokeJobAsync(string id, InvokeJobOptions? options = null);

        void QueueInvokeJob(string id, DateTime dueDate, InvokeJobOptions? options = null);
    }
}