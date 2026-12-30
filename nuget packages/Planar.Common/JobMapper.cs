using Microsoft.Extensions.Logging;
using Planar.Job;
using Planar.Job.Attributes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Planar.Common
{
    internal class JobMapper
    {
#if NETSTANDARD2_0
        private readonly ILogger _logger;
#else
        private readonly ILogger? _logger;
#endif

        public JobMapper(ILogger logger)
        {
            _logger = logger;
        }

        public JobMapper()
        {
        }

        public void MapJobInstanceProperties(IJobExecutionContext context, object instance)
        {
            try
            {
                var allProperties = ReflectionHelper.GetProperties(instance);
                foreach (var prop in allProperties)
                {
                    if (prop.Name.StartsWith(Consts.ConstPrefix)) { continue; }

                    var jobAttribute = prop.GetCustomAttribute<JobDataAttribute>();
                    if (jobAttribute != null)
                    {
                        var item = context.JobDetails.JobDataMap.FirstOrDefault(i => string.Equals(i.Key, prop.Name, StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrWhiteSpace(item.Key))
                        {
                            MapProperty(context.JobDetails.Key, prop, item, instance);
                        }
                    }

                    var triggerAttribute = prop.GetCustomAttribute<TriggerDataAttribute>();
                    if (triggerAttribute != null)
                    {
                        var item = context.TriggerDetails.TriggerDataMap.FirstOrDefault(i => string.Equals(i.Key, prop.Name, StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrWhiteSpace(item.Key))
                        {
                            MapProperty(context.JobDetails.Key, prop, item, instance);
                        }
                    }

                    var mergedAttribute = prop.GetCustomAttribute<MergedDataAttribute>();
                    if (mergedAttribute != null)
                    {
                        var item = context.MergedJobDataMap.FirstOrDefault(i => string.Equals(i.Key, prop.Name, StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrWhiteSpace(item.Key))
                        {
                            MapProperty(context.JobDetails.Key, prop, item, instance);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                var source = nameof(MapJobInstanceProperties);
                _logger?.LogError(ex, "Fail at {Source} with job {Group}.{Name}", source, context.JobDetails.Key.Group, context.JobDetails.Key.Name);
                throw new PlanarJobException("Fail to map job instance properties", ex);
            }
        }

#if NETSTANDARD2_0

        private void MapProperty(IKey jobKey, PropertyInfo prop, KeyValuePair<string, string> data, object instance)
#else

        private void MapProperty(IKey jobKey, PropertyInfo? prop, KeyValuePair<string, string?> data, object instance)
#endif
        {
            if (prop == null) { return; }

            try
            {
                var underlyingType = Nullable.GetUnderlyingType(prop.PropertyType);
                var finalType = underlyingType ?? prop.PropertyType;

                // nullable property with null value in data
                if (underlyingType != null && string.IsNullOrEmpty(PlanarConvert.ToString(data.Value))) { return; }

                var value = Convert.ChangeType(data.Value, finalType);
                prop.SetValue(instance, value);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex,
                    "Fail to map data key '{Key}' with value {Value} to property {Name} of job {JobGroup}.{JobName}",
                    data.Key, data.Value, prop.Name, jobKey.Group, jobKey.Name);
            }
        }
    }
}