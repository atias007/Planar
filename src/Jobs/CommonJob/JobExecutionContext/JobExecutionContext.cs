using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Planar.Job
{
    internal class JobExecutionContext : IJobExecutionContext
    {
#if NETSTANDARD2_0
        public Dictionary<string, string> JobSettings { get; set; } = new Dictionary<string, string>(); // *** DONT USE C# 12 STYLE ** //
#else
        public Dictionary<string, string?> JobSettings { get; set; } = new Dictionary<string, string?>(); // *** DONT USE C# 12 STYLE ** //
#endif

        public IDataMap MergedJobDataMap { get; set; } = new DataMap();
        public string FireInstanceId { get; set; } = string.Empty;
        public DateTimeOffset FireTime { get; set; }
        public DateTimeOffset? NextFireTime { get; set; }
        public DateTimeOffset? ScheduledFireTime { get; set; }
        public DateTimeOffset? PreviousFireTime { get; set; }
        public bool Recovering { get; set; }
        public int RefireCount { get; set; }
        public int JobPort { get; set; }
        public int JobFailOverPort { get; set; }
        public IJobDetail JobDetails { get; set; } = new JobDetail();
        public ITriggerDetail TriggerDetails { get; set; } = new TriggerDetail();
        public string Environment { get; set; } = string.Empty;

        internal void FillMergedJobDataMap()
        {
            var merged = MergeDictionaries(JobDetails.JobDataMap, TriggerDetails.TriggerDataMap);
            MergedJobDataMap = new DataMap(merged);
        }

#if NETSTANDARD2_0

        private static SortedDictionary<string, string> MergeDictionaries(
            IReadOnlyDictionary<string, string> dicA,
            IReadOnlyDictionary<string, string> dicB)
        {
            if (dicA == null) throw new ArgumentNullException(nameof(dicA));
            if (dicB == null) throw new ArgumentNullException(nameof(dicB));

            var result = new SortedDictionary<string, string>(
                dicA.ToDictionary(kvp => kvp.Key, kvp => kvp.Value),
                StringComparer.Ordinal);

            foreach (var kvp in dicB)
            {
                result[kvp.Key] = kvp.Value; // adds a new key, or overwrites the value from dicA
            }

            return result;
        }

#else
        private static SortedDictionary<string, string?> MergeDictionaries(
            IReadOnlyDictionary<string, string?> dicA,
            IReadOnlyDictionary<string, string?> dicB)
        {
            if (dicA == null) throw new ArgumentNullException(nameof(dicA));
            if (dicB == null) throw new ArgumentNullException(nameof(dicB));

            var result = new SortedDictionary<string, string?>(
                dicA.ToDictionary(kvp => kvp.Key, kvp => kvp.Value),
                StringComparer.Ordinal);

            foreach (var kvp in dicB)
            {
                result[kvp.Key] = kvp.Value; // adds a new key, or overwrites the value from dicA
            }

            return result;
        }
#endif
    }
}