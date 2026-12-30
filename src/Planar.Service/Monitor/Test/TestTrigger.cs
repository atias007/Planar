using Quartz;
using System;
using System.Collections.Generic;

namespace Planar.Service.Monitor.Test;

// ****** ATTENTION: any changes should reflect in Monitor Util ******
internal class TestTrigger : ITrigger
{
    public TestTrigger(JobKey jobKey)
    {
        IDictionary<string, object?> dict = new Dictionary<string, object?>
        {
            { Consts.TriggerId, "h5qhcyhjh4l" }
        };

        JobKey = jobKey;
        JobDataMap = new JobDataMap(dict);
    }

    public TriggerKey Key => new("Test", "TestTrigger");

    public JobKey JobKey { get; set; }

    public string Description => "Test Trigger";

    public string CalendarName => "TestCalendar";

    public JobDataMap JobDataMap { get; set; }

    public DateTimeOffset? FinalFireTimeUtc => DateTimeOffset.UtcNow.AddMinutes(5);

    public DateTimeOffset? EndTimeUtc => DateTimeOffset.UtcNow;

    public DateTimeOffset StartTimeUtc => DateTimeOffset.UtcNow.AddMinutes(-5);

    public int Priority { get; set; } = 5;

    public string? ExecutionGroup => null;

    public PreferredNode PreferredNode => PreferredNode.Auto;

    public RetryPolicy? RetryPolicy => null;

    public int RetryAttempt => 0;

    public int MisfireInstructionCode => 0;

    public bool MayFireAgain => true;

    public DateTimeOffset? NextFireTimeUtc => DateTimeOffset.UtcNow.AddMinutes(1);

    public DateTimeOffset? PreviousFireTimeUtc => DateTimeOffset.UtcNow.AddMinutes(-1);

    public ITrigger Clone()
    {
        return this;
    }

    public DateTimeOffset? GetFireTimeAfter(DateTimeOffset? afterTime)
    {
        return null;
    }

    public IScheduleBuilder GetScheduleBuilder()
    {
        throw new NotImplementedException();
    }

    public TriggerBuilder<IJob> GetTriggerBuilder()
    {
        throw new NotImplementedException();
    }
}

// ****** ATTENTION: any changes should reflect in Monitor Util ******