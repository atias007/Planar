using System;

namespace Planar.Client.Entities
{
    public class RunningJobDetails : JobBasicDetails
    {
        public string FireInstanceId { get; set; } = string.Empty;

        public DateTime? ScheduledFireTime { get; set; }

        public DateTime FireTime { get; set; }

        public TimeSpan RunTime { get; set; }

        public string TriggerName { get; set; } = string.Empty;

        public int ExceptionsCount { get; set; }

        public int? EffectedRows { get; set; }

        public int Progress { get; set; }

        public TimeSpan? EstimatedEndTime { get; set; }
    }
}