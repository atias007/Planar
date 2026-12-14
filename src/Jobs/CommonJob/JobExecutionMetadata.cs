using System;
using System.Threading;
using IJobExecutionContext = Quartz.IJobExecutionContext;

namespace CommonJob;

public class JobExecutionMetadata
{
    public int? EffectedRows { get; set; }
    public byte? Progress { get; set; }
    public bool HasWarnings { get; set; }

    public int _exceptionCount;

    public int ExceptionCount => _exceptionCount;

    public string ProgressText
    {
        get
        {
            var ef = EffectedRows.HasValue ? EffectedRows.Value.ToString() : "N";
            var ec = _exceptionCount.ToString();
            var hw = HasWarnings ? "Y" : "N";
            return $"{ef}|{ec}|{hw}";
        }
    }

    private static readonly Lock Locker = new();

    public Exception? UnhandledException { get; set; }

    public bool IsRunningFail => !IsRunningSuccess;
    public bool IsRunningSuccess => UnhandledException == null;

    public void IncrementExceptionCount()
    {
        Interlocked.Increment(ref _exceptionCount);
    }

    public static JobExecutionMetadata GetInstance(IJobExecutionContext context)
    {
        lock (Locker)
        {
            if (context.Result is not JobExecutionMetadata result)
            {
                result = new JobExecutionMetadata();
                context.Result = result;
            }

            return result;
        }
    }
}