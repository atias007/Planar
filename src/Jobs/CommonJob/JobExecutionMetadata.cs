using System;
using System.Threading;
using IJobExecutionContext = Quartz.IJobExecutionContext;

namespace CommonJob;

public class JobExecutionMetadata
{
    private static readonly Lock Locker = new();
    private int _exceptionCount;
    private bool _hasWarnings;
    private bool _healthCheck;
    public int? EffectedRows { get; set; }
    public int ExceptionCount => _exceptionCount;
    public bool HasWarnings => _hasWarnings;
    public bool HealthCheck => _healthCheck;
    public bool IsRunningFail => !IsRunningSuccess;
    public bool IsRunningSuccess => UnhandledException == null;
    public byte? Progress { get; set; }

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

    public Exception? UnhandledException { get; set; }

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

    public void IncrementExceptionCount()
    {
        Interlocked.Increment(ref _exceptionCount);
    }

    public void SetHasWarnings()
    {
        _hasWarnings = true;
    }

    public void SetHealthCheck()
    {
        _healthCheck = true;
    }
}