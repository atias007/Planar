using Microsoft.Extensions.Logging;
using System;

namespace Planar.Common
{
    public class GeneralSettings
    {
        public int MaxConcurrency { get; set; }
        public string ServiceName { get; set; } = string.Empty;
        public string InstanceId { get; set; } = string.Empty;
        public TimeSpan JobAutoStopSpan { get; set; }
        public TimeSpan? PersistRunningJobsSpan { get; set; }
        public int HttpPort { get; set; }
        public int HttpsPort { get; set; }
        public int JobPort { get; set; }
        public bool UseHttpsRedirect { get; set; }
        public bool UseHttps { get; set; }
        public string Environment { get; set; } = string.Empty;
        public bool OpenApiUI { get; set; }
        public bool DeveloperExceptionPage { get; set; }
        public TimeSpan SchedulerStartupDelay { get; set; }
        public int ConcurrencyRateLimiting { get; set; }
        public LogLevel LogLevel { get; set; }
        public string? CertificateFile { get; set; }
        public string? CertificatePassword { get; set; }
        public bool EncryptAllSettings { get; set; }
        public string EncryptionKey { get; set; } = string.Empty;

        public byte[]? EncryptionKeyBytes { get; set; }

        public int ApiPort => UseHttps ? HttpsPort : HttpPort;

        public bool IsDevelopment => Environment.Equals("Development", StringComparison.OrdinalIgnoreCase);
    }
}