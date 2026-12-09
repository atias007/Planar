using Planar.Job;

namespace Common;

public class FinalizeDetails(IBaseJob baseJob, bool success)
{
    public string Key { get; } = baseJob.Context.JobDetails.Key.ToString() ?? string.Empty;
    public int? EffectedRows { get; } = baseJob.EffectedRows;

    public bool Success { get; } = success;

    public string FireInstanceId { get; } = baseJob.Context.FireInstanceId;

    public DateTimeOffset FireTime { get; } = baseJob.Context.FireTime;
}

#pragma warning disable SA1402 // File may only contain a single type

public sealed class FinalizeDetails<T>(T data, IBaseJob baseJob, bool success) : FinalizeDetails(baseJob, success)
#pragma warning restore SA1402 // File may only contain a single type
{
    public T Data { get; } = data;
}