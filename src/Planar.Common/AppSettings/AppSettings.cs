using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Planar.Common.Exceptions;
using Planar.Common.Helpers;
using Planar.Common.Validation;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Net.Security;
using System.Text;
using EC = Planar.Common.EnvironmentVariableConsts;

namespace Planar.Common;

public enum AuthMode
{
    AllAnonymous = 0,
    ViewAnonymous = 1,
    Authenticate = 2
}

public static class AppSettings
{
    private const string general = "general";

    public static GeneralSettings General { get; private set; } = new();

    public static AuthenticationSettings Authentication { get; private set; } = new();

    public static ClusterSettings Cluster { get; private set; } = new();

    public static RetentionSettings Retention { get; private set; } = new();

    public static DatabaseSettings Database { get; private set; } = new();

    public static MonitorSettings Monitor { get; private set; } = new();

    public static ConnectorsSettings Connectors { get; private set; } = new();

    public static ProtectionSettings Protection { get; private set; } = new();

    public static void Initialize(IConfiguration configuration)
    {
        Console.WriteLine("[x] Initialize AppSettings");

        const string instanceId = "instance id";

        InitializeEnvironment(configuration);
        InitializeConnectionString(configuration);
        InitializeMaxConcurrency(configuration);
        InitializePersistenceSpan(configuration);
        InitializePorts(configuration);
        InitializeLogLevel(configuration);
        InitializeAuthentication(configuration);
        InitializeMonitor(configuration);
        InitializeProtection(configuration);
        InitializeConnectors(configuration);

        // Database
        const string database = "database";
        Database.Provider = GetSettings(configuration, EC.DatabaseProviderVariableKey, database, "provider", "Sqlite");
        Database.RunMigration = GetSettings(configuration, EC.RunDatabaseMigrationVariableKey, database, "run migration", true);
        DbFactory.SetDatabaseProvider();

        // General
        General.InstanceId = GetSettings(configuration, EC.InstanceIdVariableKey, general, instanceId, "AUTO");
        General.ServiceName = GetSettings(configuration, EC.ServiceNameVariableKey, general, "service name", "PlanarService");
        General.JobAutoStopSpan = GetSettings(configuration, EC.JobAutoStopSpanVariableKey, general, "job auto stop span", TimeSpan.FromHours(2));
        General.OpenApiUI = GetSettings(configuration, EC.OpenApiUIVariableKey, general, "open api ui", true);
        General.DeveloperExceptionPage = GetSettings(configuration, EC.DeveloperExceptionPageVariableKey, general, "developer exception page", true);
        General.SchedulerStartupDelay = GetSettings(configuration, EC.SchedulerStartupDelayVariableKey, general, "scheduler startup delay", TimeSpan.FromSeconds(30));
        General.ConcurrencyRateLimiting = GetSettings(configuration, EC.ConcurrencyRateLimitingVariableKey, general, "concurrency rate limiting", 10);
        General.EncryptAllSettings = GetSettings(configuration, EC.EncryptAllSettingsVariableKey, general, "encrypt all settings", false);
        General.UseHttpsRedirect = GetSettings(configuration, EC.UseHttpsRedirectVariableKey, general, "use https redirect", true);
        General.UseHttps = GetSettings(configuration, EC.UseHttpsVariableKey, general, "use https", false);
        General.EncryptionKey = GetSettings(configuration, string.Empty, general, "encryption key", string.Empty);

        // Cluster
        const string cluster = "cluster";
        Cluster.Clustering = GetSettings(configuration, EC.ClusteringVariableKey, cluster, "clustering", false);
        Cluster.CheckinInterval = GetSettings(configuration, EC.ClusteringCheckinIntervalVariableKey, cluster, "checkin interval", TimeSpan.FromSeconds(5));
        Cluster.CheckinMisfireThreshold = GetSettings(configuration, EC.ClusteringCheckinMisfireThresholdVariableKey, cluster, "checkin misfire threshold", TimeSpan.FromSeconds(5));
        Cluster.HealthCheckInterval = GetSettings(configuration, EC.ClusterHealthCheckIntervalVariableKey, cluster, "health check interval", TimeSpan.FromMinutes(1));
        Cluster.Port = GetSettings(configuration, EC.ClusterPortVariableKey, cluster, "port", 12306);

        // Retention
        const string retention = "retention";
        Retention.TraceRetentionDays = GetSettings(configuration, EC.TraceRetentionDaysVariableKey, retention, "trace retention days", 365);
        Retention.JobLogRetentionDays = GetSettings(configuration, EC.JobLogRetentionDaysVariableKey, retention, "job log retention days", 365);
        Retention.StatisticsRetentionDays = GetSettings(configuration, EC.MetricssRetentionDaysVariableKey, retention, "statistics retention days", 365);

        // === Validation ===
        ValidateRequired(Database.Provider, "provider");
        ValidateRequired(General.ConcurrencyRateLimiting, "concurrency rate limiting");
        ValidateMinimumValue(General.ConcurrencyRateLimiting, minimum: 1, "concurrency rate limiting");
        ValidateRequired(General.InstanceId, instanceId);
        ValidateMaxLength(General.InstanceId, maxLength: 50, instanceId);
        ValidateMinLength(General.InstanceId, minLength: 3, instanceId);

        if (!ValidationUtil.IsValidNodeInstanceId(General.InstanceId))
        {
            throw new AppSettingsException($"'instance id' value '{General.InstanceId}' is invalid. valid values are: a-z, A-Z, 0-9, -, _");
        }

        if (Cluster.Clustering && !Database.ProviderAllowClustering)
        {
            throw new AppSettingsException($"'Clustering' is possible when database provider is {Database.Provider}");
        }

        if (!string.IsNullOrWhiteSpace(General.EncryptionKey))
        {
            var bytes = Convert.FromBase64String(General.EncryptionKey);
            if (bytes.Length != 32)
            {
                var suggestion = Convert.ToBase64String(AesGcmStringCipher.NewKey());
                throw new AppSettingsException($"'encryption key' must be 32 bytes base64 encoding string. current length is {bytes.Length}. Suggested key: {suggestion}");
            }

            General.EncryptionKeyBytes = bytes;
        }
    }

    private static void InitializeEnvironment(IConfiguration configuration)
    {
        General.Environment = GetSettings(configuration, EC.EnvironmentVariableKey, general, "environment", Consts.ProductionEnvironment);
        Global.Environment = General.Environment;
        if (General.Environment == Consts.ProductionEnvironment)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine(string.Empty.PadLeft(40, '*'));
            Console.WriteLine($"ATTENTION: Planar is running in {Consts.ProductionEnvironment} mode");
            Console.WriteLine(string.Empty.PadLeft(40, '*'));
            Console.ResetColor();
        }
    }

    private static T ValidateEnum<T>(string? value, string fieldName)
        where T : struct, Enum
    {
        if (!Enum.TryParse<T>(value, ignoreCase: true, out var result))
        {
            var allValues = Enum.GetValues<T>().Select(v => v.ToString().ToLower());
            var title = string.Join(',', allValues);
            throw new AppSettingsException($"'{fieldName}' value '{value}' is invalid. valid values are: {title}");
        }

        return result;
    }

    private static void ValidateRequired(string? value, string fieldName, string? when = null)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            if (string.IsNullOrWhiteSpace(when))
            {
                throw new AppSettingsException($"'{fieldName}' is required. current value is null or empty");
            }
            else
            {
                throw new AppSettingsException($"'{fieldName}' is required when {when}. current value is null or empty");
            }
        }
    }

    private static void ValidateRequired(int? value, string fieldName)
    {
        if (value == null)
        {
            throw new AppSettingsException($"'{fieldName}' is required. current value is null or empty");
        }
    }

    private static void ValidateUri(string? value, string fieldName)
    {
        if (value == null) { return; }
        if (!Uri.TryCreate(value, UriKind.Absolute, out _))
        {
            throw new AppSettingsException($"'{fieldName}' is invalid uri. current value is '{value}'");
        }
    }

    private static void ValidateMaxLength(string? value, int maxLength, string fieldName)
    {
        if (value == null) { return; }
        if (value.Length > maxLength)
        {
            throw new AppSettingsException($"'{fieldName}' have maximum length of {maxLength}. current length is {value.Length}");
        }
    }

    private static void ValidateMinLength(string? value, int minLength, string fieldName)
    {
        if (value == null) { return; }
        if (value.Length < minLength)
        {
            throw new AppSettingsException($"'{fieldName}' have minimum length of {minLength}. current length is {value.Length}");
        }
    }

    private static void ValidateMinimumValue(int? value, int minimum, string fieldName)
    {
        if (value == null) { return; }
        if (value < minimum)
        {
            throw new AppSettingsException($"'{fieldName}' have minimum value of 1. current value is {value}");
        }
    }

    private static void InitializeProtection(IConfiguration configuration)
    {
        const string protection = "protection";
        Protection.MaxMemoryUsage = GetSettings(configuration, EC.ProtectionMaxMemoryUsage, protection, "max memory usage", 5000);
        Protection.RestartOnHighMemoryUsage = GetSettings(configuration, EC.ProtectionRestartOnHighMemoryUsage, protection, "restart on high memory usage", true);
        Protection.WaitBeforeRestart = GetSettings(configuration, EC.ProtectionWaitBeforeRestart, protection, "wait before restart", TimeSpan.FromMinutes(5));
        Protection.RegularRestartExpression = GetNullableSettings(configuration, EC.RegularRestartExpression, protection, "regular restart expression");

        ValidateMinimumValue(Protection.MaxMemoryUsage, minimum: 1000, "max memory usage");

        if (Protection.WaitBeforeRestart.TotalMinutes < 1)
        {
            throw new AppSettingsException("'wait before restart' is invalid. minimum value is 1 minute");
        }

        if (Protection.HasRegularRestart && !ValidationUtil.IsValidCronExpression(Protection.RegularRestartExpression))
        {
            throw new AppSettingsException($"regular restart expression '{Protection.RegularRestartExpression}' is invalid cron expression");
        }
    }

    private static void InitializeMonitor(IConfiguration configuration)
    {
        const string monitor = "monitor";
        Monitor.MaxAlertsPerMonitor = GetSettings(configuration, EC.MonitorMaxAlerts, monitor, "max alerts per monitor", 10);
        Monitor.MaxAlertsPeriod = GetSettings(configuration, EC.MonitorMaxAlertsPeriod, monitor, "max alerts period", TimeSpan.FromDays(1));
        Monitor.ManualMuteMaxPeriod = GetSettings(configuration, EC.MonitorManualMuteMaxPeriod, monitor, "manual mute max period", TimeSpan.FromDays(1));

        ValidateMinimumValue(Monitor.MaxAlertsPerMonitor, minimum: 1, "max alerts per monitor");

        if (Monitor.MaxAlertsPeriod.TotalHours < 1)
        {
            throw new AppSettingsException("'max alerts period' value is invalid. minimum value is 1 hour");
        }

        if (Monitor.ManualMuteMaxPeriod.TotalHours < 1)
        {
            throw new AppSettingsException("'manual mute max period' value is invalid. minimum value is 1 hour");
        }
    }

    private static void InitializeConnectors(IConfiguration configuration)
    {
        const string connectors_redis = "connectors:redis";
        const string connectors_twilio_sms = "connectors:twilio sms";
        const string connectors_rabbitmq = "connectors:rabbitmq";
        const string connectors_smtp = "connectors:smtp";
        const string endpoints_have_value = "rabbitmq endpoints have value";
        const string ssl_has_value = "rabbitmq ssl has value";

        Connectors.Rest = RestConnectorSettings.GetInstance(GetNullableSettings(configuration, string.Empty, "connectors:rest", "default url"));
        Connectors.Teams = TeamsConnectorSettings.GetInstance(GetNullableSettings(configuration, string.Empty, "connectors:teams", "default url"));

        Connectors.TwilioSms = TwilioSmsConnectorSettings.GetInstance(
            GetSettings(configuration, string.Empty, connectors_twilio_sms, "account sid", string.Empty),
            GetSettings(configuration, string.Empty, connectors_twilio_sms, "auth token", string.Empty),
            GetSettings(configuration, string.Empty, connectors_twilio_sms, "from number", string.Empty)
        );

        Connectors.TwilioSms?.DefaultPhonePrefix = GetNullableSettings(configuration, string.Empty, connectors_twilio_sms, "default phone prefix");

        Connectors.Redis = RedisConnectorSettings.GetInstance([.. GetSettings(configuration, string.Empty, connectors_redis, "endpoints", string.Empty).Split(',')]);
        Connectors.Redis?.Password = GetNullableSettings(configuration, string.Empty, connectors_redis, "password");
        Connectors.Redis?.User = GetNullableSettings(configuration, string.Empty, connectors_redis, "user");
        Connectors.Redis?.Database = GetSettings(configuration, string.Empty, connectors_redis, "db", (ushort)0);
        Connectors.Redis?.StreamName = GetNullableSettings(configuration, string.Empty, connectors_redis, "stream name");
        Connectors.Redis?.StreamSize = GetSettings(configuration, string.Empty, connectors_redis, "stream size", 1000);
        Connectors.Redis?.PubSubChannel = GetNullableSettings(configuration, string.Empty, connectors_redis, "pub sub channel");
        Connectors.Redis?.Ssl = GetSettings(configuration, string.Empty, connectors_redis, "ssl", false);
        Connectors.Redis?.ServiceName = GetNullableSettings(configuration, string.Empty, connectors_redis, "service name");
        if (string.IsNullOrWhiteSpace(Connectors.Redis?.StreamName)) { Connectors.Redis?.StreamName = null; }
        ValidateMinimumValue(Connectors.Redis?.StreamSize, minimum: 50, "redis stream size");

        Connectors.RabbitMq = RabbitMqConnectorSettings.GetInstance(
            configuration.GetSection($"{connectors_rabbitmq}:endpoints").Get<List<RabbitMqEndpoint>>() ?? [],
            GetSettings(configuration, string.Empty, connectors_rabbitmq, "username", string.Empty),
            GetSettings(configuration, string.Empty, connectors_rabbitmq, "password", string.Empty));

        Connectors.RabbitMq?.VirtualHost = GetSettings(configuration, string.Empty, connectors_rabbitmq, "virtual host", "/");
        Connectors.RabbitMq?.Exchange = GetNullableSettings(configuration, string.Empty, connectors_rabbitmq, "exchange");
        Connectors.RabbitMq?.RoutingKey = GetNullableSettings(configuration, string.Empty, connectors_rabbitmq, "routing key");
        var ssl = GetSettings(configuration, string.Empty, connectors_rabbitmq, "ssl:enable", false);
        if (ssl)
        {
            Connectors.RabbitMq?.Ssl = new RabbitMqSslSettings
            {
                Enable = ssl,
                PolicyErrors = GetSettings(configuration, string.Empty, connectors_rabbitmq, "ssl:policy errors", "none"),
                CertPassphrase = GetNullableSettings(configuration, string.Empty, connectors_rabbitmq, "ssl:cert passphrase"),
                CertPath = GetNullableSettings(configuration, string.Empty, connectors_rabbitmq, "ssl:cert path")
            };
        }

        if (Connectors.RabbitMq?.Ssl != null)
        {
            ValidateRequired(Connectors.RabbitMq.Ssl.CertPassphrase, "rabbitmq -> ssl -> cert passphrase", ssl_has_value);
            ValidateRequired(Connectors.RabbitMq.Ssl.CertPath, "rabbitmq -> ssl -> cert path", ssl_has_value);
            ValidateEnum<SslPolicyErrors>(Connectors.RabbitMq.Ssl.PolicyErrors, "rabbitmq -> ssl -> policy errors");
        }

        if (Connectors.RabbitMq?.Endpoints.Count > 0)
        {
            ValidateRequired(Connectors.RabbitMq.Username, "rabbitmq -> username", endpoints_have_value);
            ValidateRequired(Connectors.RabbitMq.Password, "rabbitmq -> password", endpoints_have_value);
            ValidateRequired(Connectors.RabbitMq.Exchange, "rabbitmq -> exchange", endpoints_have_value);
            ValidateRequired(Connectors.RabbitMq.RoutingKey, "rabbitmq -> routing key", endpoints_have_value);
        }

        Connectors.Telegram = TelegramConnectorSettings.GetInstance(
            GetNullableSettings(configuration, string.Empty, "connectors:telegram", "bot token"),
            GetNullableSettings(configuration, string.Empty, "connectors:telegram", "chat id")
            );

        Connectors.Smtp = SmtpConnectorSettings.GetInstance(GetSettings(configuration, EC.SmtpHost, connectors_smtp, "host", string.Empty));
        Connectors.Smtp?.Port = GetSettings(configuration, EC.SmtpPort, connectors_smtp, "port", 25);
        Connectors.Smtp?.FromAddress = GetNullableSettings(configuration, EC.SmtpFromAddress, connectors_smtp, "from address");
        Connectors.Smtp?.FromName = GetNullableSettings(configuration, EC.SmtpFromName, connectors_smtp, "from name");
        Connectors.Smtp?.Username = GetNullableSettings(configuration, EC.SmtpUsername, connectors_smtp, "username");
        Connectors.Smtp?.Password = GetNullableSettings(configuration, EC.SmtpPassword, connectors_smtp, "password");
        Connectors.Smtp?.UseDefaultCredentials = GetSettings(configuration, EC.UseSmtpDefaultCredentials, connectors_smtp, "default credentials", false);
        Connectors.Smtp?.HtmlImageInternalBaseUrl = GetNullableSettings(configuration, EC.SmtpHtmlImageInternalBaseUrl, connectors_smtp, "html image internal base url");
        if (Connectors.Smtp != null)
        {
            var imageMode = GetSettings(configuration, EC.SmtpHtmlImageMode, connectors_smtp, "html image mode", "embedded");
            ValidateRequired(imageMode, "html image mode");
            var result = ValidateEnum<ImageMode>(imageMode, "html image mode");
            ValidateMaxLength(Connectors.Smtp.HtmlImageInternalBaseUrl, maxLength: 1000, "html image internal base url");
            Connectors.Smtp.HtmlImageMode = result;

            if (Connectors.Smtp.HtmlImageMode == ImageMode.Internal)
            {
                ValidateUri(Connectors.Smtp.HtmlImageInternalBaseUrl, "html image internal base url");
            }

            if (!Connectors.Smtp.UseDefaultCredentials)
            {
                ValidateRequired(Connectors.Smtp.Username, "smtp username", "use default credentials is false");
                ValidateRequired(Connectors.Smtp.Password, "smtp password", "use default credentials is false");
            }
        }
    }

    private static void InitializePersistenceSpan(IConfiguration configuration)
    {
        General.PersistRunningJobsSpan = GetSettings(configuration, EC.PersistRunningJobsSpanVariableKey, general, "persist running jobs span", Consts.PersistRunningJobsSpanDefaultValue);

        if (General.PersistRunningJobsSpan == TimeSpan.Zero)
        {
            General.PersistRunningJobsSpan = null;
        }
        else if (General.PersistRunningJobsSpan.GetValueOrDefault().TotalMinutes < 1)
        {
            throw new AppSettingsException($"'persist running jobs span' settings is less then 1 minute. value is {General.PersistRunningJobsSpan.GetValueOrDefault():hh\\:mm\\:ss}");
        }
    }

    private static void InitializeMaxConcurrency(IConfiguration configuration)
    {
        General.MaxConcurrency = GetSettings<int>(configuration, EC.MaxConcurrencyVariableKey, general, "max concurrency");

        if (General.MaxConcurrency == default)
        {
            Console.ForegroundColor = ConsoleColor.DarkYellow;
            Console.WriteLine($"WARNING: 'max concurrency' settings is null. Set to default value {Consts.MaxConcurrencyDefaultValue}");
            Console.ResetColor();
            General.MaxConcurrency = Consts.MaxConcurrencyDefaultValue;
        }

        if (General.MaxConcurrency < 1)
        {
            Console.ForegroundColor = ConsoleColor.DarkYellow;
            Console.WriteLine($"WARNING: 'max concurrency' settings is less then 1 ({General.MaxConcurrency}). Set to default value {Consts.MaxConcurrencyDefaultValue}");
            Console.ResetColor();
            General.MaxConcurrency = Consts.MaxConcurrencyDefaultValue;
        }
    }

    private static void InitializeConnectionString(IConfiguration configuration)
    {
        Database.ConnectionString = GetSettings(configuration, EC.ConnectionStringVariableKey, "database", "connection string", string.Empty);

        if (string.IsNullOrEmpty(Database.ConnectionString)) { return; }
        DbFactory.HandleConnectionString();
    }

    public static void TestDatabasePermission()
    {
        DbFactory.TestDatabasePermission().Wait();
    }

    public static void TestConnectionString()
    {
        DbFactory.TestConnectionString().Wait();
    }

    private static void InitializePorts(IConfiguration configuration)
    {
        General.HttpPort = GetSettings(configuration, EC.HttpPortVariableKey, general, "http port", 2306);
        General.HttpsPort = GetSettings(configuration, EC.HttpsPortVariableKey, general, "https port", 2610);
        General.JobPort = GetSettings(configuration, EC.JobPortVariableKey, general, "job port", 206);

        ValidatePort(General.HttpPort, "http port");
        ValidatePort(General.HttpsPort, "https port");
        ValidatePort(General.JobPort, "job port");
    }

    private static void ValidatePort(int port, string name)
    {
        if (port > 0 && port < 65535) { return; }
        throw new AppSettingsException($"'{name}' with value {port} is not valid port number. value must between 0 to 65535");
    }

    private static void InitializeLogLevel(IConfiguration configuration)
    {
        var level = GetSettings(configuration, EC.LogLevelVariableKey, general, "log level", LogLevel.Information.ToString());
        if (Enum.TryParse<LogLevel>(level, true, out var tempLevel))
        {
            General.LogLevel = tempLevel;
        }
        else
        {
            General.LogLevel = LogLevel.Information;
        }

        Global.LogLevel = General.LogLevel;
    }

    private static void InitializeAuthentication(IConfiguration configuration)
    {
        const string authentication = "authentication";

        var mode = GetSettings(configuration, EC.AuthenticationModeVariableKey, authentication, "mode", AuthMode.AllAnonymous.ToString());
        Authentication.Secret = GetSettings(configuration, EC.AuthenticationSecretVariableKey, authentication, "secret", string.Empty);
        Authentication.TokenExpire = GetSettings(configuration, EC.AuthenticationTokenExpireVariableKey, authentication, "token expire", TimeSpan.FromMinutes(20));
        Authentication.ApiSecurityHeaders = GetSettings(configuration, EC.AuthenticationApiSecurityHeadersVariableKey, authentication, "api security headers", false);

        mode = mode.Replace(" ", string.Empty);
        if (Enum.TryParse<AuthMode>(mode, true, out var tempMode))
        {
            Authentication.Mode = tempMode;
        }
        else
        {
            throw new AppSettingsException($"authentication mode {mode} is invalid");
        }

        if (Authentication.Mode == AuthMode.AllAnonymous) { return; }

        if (string.IsNullOrWhiteSpace(Authentication.Secret))
        {
            throw new AppSettingsException($"authentication secret must have value when authentication mode is {Authentication.Mode}");
        }

        if (Authentication.Secret.Length < 65)
        {
            throw new AppSettingsException($"authentication secret must have minimum length of 65 characters. Current length is {Authentication.Secret.Length}");
        }

        if (Authentication.Secret.Length > 256)
        {
            throw new AppSettingsException($"authentication secret must have maximum length of 256 characters. Current length is {Authentication.Secret.Length}");
        }

        if (Authentication.TokenExpire.TotalMinutes < 1)
        {
            throw new AppSettingsException($"authentication token expire have minimum value of 1 minute. Current length is {Authentication.TokenExpire.TotalSeconds:N0} seconds");
        }

        Authentication.Key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Authentication.Secret));
    }

    public static T GetSettings<T>(IConfiguration configuration, string environmentKey, string section, string appSettingsKey, T defaultValue = default)
        where T : struct
    {
        // Environment Variable
        var property =
            string.IsNullOrWhiteSpace(environmentKey) ?
            null :
            configuration.GetValue<T?>(environmentKey);

        // AppSettings File
        property ??= configuration.GetValue<T?>($"{section}:{appSettingsKey}");

        // Default Value
        property ??= defaultValue;

        return property.GetValueOrDefault();
    }

    public static string GetSettings(IConfiguration configuration, string environmentKey, string section, string appSettingsKey, string defaultValue)
    {
        // Environment Variable
        var property = configuration.GetValue<string>(environmentKey);

        // AppSettings File
        property ??= configuration.GetValue<string>($"{section}:{appSettingsKey}");

        // Default Value
        property ??= defaultValue;

        return property;
    }

    public static string? GetNullableSettings(IConfiguration configuration, string environmentKey, string section, string appSettingsKey)
    {
        // Environment Variable
        var property = configuration.GetValue<string>(environmentKey);

        // AppSettings File
        property ??= configuration.GetValue<string>($"{section}:{appSettingsKey}");

        return property;
    }
}