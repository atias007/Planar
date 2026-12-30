using Mapster;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Planar.API.Common.Entities;
using Planar.Common;
using Planar.Service.API.Helpers;
using Planar.Service.Calendars;
using Planar.Service.Data;
using Planar.Service.Exceptions;
using Planar.Service.General;
using Planar.Service.General.Hash;
using Planar.Service.Model;
using Quartz;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace Planar.Service.API;

public class ServiceDomain(IServiceProvider serviceProvider) : BaseLazyBL<ServiceDomain, IServiceData>(serviceProvider)
{
    public async Task<ApplyResponse> Apply(HttpContext httpContext)
    {
        // Read yaml body and
        var yamls = await GetApplyYamls(httpContext);

        // Group yamls by kind
        var yamlKinds = yamls.GroupBy(y => y.Key, StringComparer.OrdinalIgnoreCase);

        // Validate known kinds
        foreach (var item in yamlKinds)
        {
            if (!Manifest.IsValid(item.Key))
            {
                throw new RestValidationException("kind", $"kind '{item.Key}' is not valid. valid kinds are: {string.Join(", ", Manifest.All)}");
            }
        }

        var responses = new List<ApplyResponse>();

        // Apply Resources
        var resources = yamlKinds.FirstOrDefault(g => g.Key.Equals(Manifest.Resource, StringComparison.OrdinalIgnoreCase));
        if (resources != null)
        {
            var resourceDomain = ServiceProvider.GetRequiredService<ResourceDomain>();
            var response = await resourceDomain.Apply([.. resources], httpContext);
            responses.Add(response);
        }

        // Apply Global Config
        var globalConfig = yamlKinds.FirstOrDefault(g => g.Key.Equals(Manifest.GlobalConfig, StringComparison.OrdinalIgnoreCase));
        if (globalConfig != null)
        {
            var configDomain = ServiceProvider.GetRequiredService<ConfigDomain>();
            var response = await configDomain.Apply([.. globalConfig], httpContext);
            responses.Add(response);
        }

        // Apply Users
        var users = yamlKinds.FirstOrDefault(g => g.Key.Equals(Manifest.User, StringComparison.OrdinalIgnoreCase));
        if (users != null)
        {
            var userDomain = ServiceProvider.GetRequiredService<UserDomain>();
            var response = await userDomain.Apply([.. users], httpContext);
            responses.Add(response);
        }

        // Apply User Passwords
        var user_passwords = yamlKinds.FirstOrDefault(g => g.Key.Equals(Manifest.UserPassword, StringComparison.OrdinalIgnoreCase));
        if (user_passwords != null)
        {
            var userDomain = ServiceProvider.GetRequiredService<UserDomain>();
            var response = await userDomain.Apply([.. user_passwords], httpContext);
            responses.Add(response);
        }

        // Apply groups
        var groups = yamlKinds.FirstOrDefault(g => g.Key.Equals(Manifest.Group, StringComparison.OrdinalIgnoreCase));
        if (groups != null)
        {
            var groupDomain = ServiceProvider.GetRequiredService<GroupDomain>();
            var response = await groupDomain.Apply([.. groups], httpContext);
            responses.Add(response);
        }

        // Apply Jobs
        var jobs = yamlKinds.FirstOrDefault(g => g.Key.Equals(Manifest.Job, StringComparison.OrdinalIgnoreCase));
        if (jobs != null)
        {
            var jobDomain = ServiceProvider.GetRequiredService<JobDomain>();
            var response = await jobDomain.Apply([.. jobs], httpContext);
            responses.Add(response);
        }

        // Apply Job-Data
        var jobData = yamlKinds.FirstOrDefault(g => g.Key.Equals(Manifest.JobData, StringComparison.OrdinalIgnoreCase));
        if (jobData != null)
        {
            var jobDomain = ServiceProvider.GetRequiredService<JobDomain>();
            var response = await jobDomain.Apply([.. jobData], httpContext);
            responses.Add(response);
        }

        // Apply Monitors
        var monitors = yamlKinds.FirstOrDefault(g => g.Key.Equals(Manifest.Monitor, StringComparison.OrdinalIgnoreCase));
        if (monitors != null)
        {
            var monitorDomain = ServiceProvider.GetRequiredService<MonitorDomain>();
            var monitorResponse = await monitorDomain.Apply([.. monitors], httpContext);
            responses.Add(monitorResponse);
        }

        // Merge all responses
        var result = ApplyResponse.Merge(responses);

        return result;
    }

    public static string GetServiceVersion()
    {
        return ServiceVersion ?? Consts.Undefined;
    }

    public async Task<AppSettingsInfo> GetServiceInfo()
    {
        var result = new AppSettingsInfo
        {
            General = Mapper.Map<GeneralSettingsInfo>(AppSettings.General),
            Database = Mapper.Map<DatabaseSettingsInfo>(AppSettings.Database),
            Authentication = Mapper.Map<AuthenticationSettingsInfo>(AppSettings.Authentication),
            Cluster = Mapper.Map<ClusterSettingsInfo>(AppSettings.Cluster),
            Retention = Mapper.Map<RetentionSettingsInfo>(AppSettings.Retention),
            Monitor = Mapper.Map<MonitorSettingsInfo>(AppSettings.Monitor),
            Protection = Mapper.Map<ProtectionSettingsInfo>(AppSettings.Protection),
            Connectors = new ConnectorsSettingsInfo()
        };

        if (AppSettings.Connectors.Smtp != null) { result.Connectors.Smtp = Mapper.Map<SmtpConnectorSettingsInfo>(AppSettings.Connectors.Smtp); }
        if (AppSettings.Connectors.Rest != null) { result.Connectors.Rest = Mapper.Map<RestConnectorSettingsInfo>(AppSettings.Connectors.Rest); }
        if (AppSettings.Connectors.Teams != null) { result.Connectors.Teams = Mapper.Map<TeamsConnectorSettingsInfo>(AppSettings.Connectors.Teams); }
        if (AppSettings.Connectors.TwilioSms != null) { result.Connectors.TwilioSms = Mapper.Map<TwilioSmsConnectorSettingsInfo>(AppSettings.Connectors.TwilioSms); }
        if (AppSettings.Connectors.Redis != null) { result.Connectors.Redis = Mapper.Map<RedisConnectorSettingsInfo>(AppSettings.Connectors.Redis); }
        if (AppSettings.Connectors.Telegram != null) { result.Connectors.Telegram = Mapper.Map<TelegramConnectorSettingsInfo>(AppSettings.Connectors.Telegram); }
        if (AppSettings.Connectors.RabbitMq != null) { result.Connectors.RabbitMq = Mapper.Map<RabbitMqConnectorSettingsInfo>(AppSettings.Connectors.RabbitMq); }

        var nodes = await ClusterUtil.GetAllNodes();
        result.General.InstanceIds = nodes.Select(n => n.InstanceId);
        if (UserRole != Roles.Administrator)
        {
            result.Database.ConnectionString = MaskSecret(result.Database.ConnectionString);
            result.Connectors.Smtp?.Password = MaskSecret(result.Connectors.Smtp?.Password);
            result.Connectors.TwilioSms?.AuthToken = MaskSecret(result.Connectors.TwilioSms?.AuthToken) ?? string.Empty;
            result.Connectors.Redis?.Password = MaskSecret(result.Connectors.Redis?.Password);
            result.Connectors.RabbitMq?.Password = MaskSecret(result.Connectors.RabbitMq?.Password) ?? string.Empty;
            result.Connectors.RabbitMq?.Ssl?.CertPassphrase = MaskSecret(result.Connectors.RabbitMq?.Ssl?.CertPassphrase);
            result.Connectors.Telegram?.DefaultBotToken = MaskSecret(result.Connectors.Telegram?.DefaultBotToken);
        }

        var currentProcess = Process.GetCurrentProcess();
        var startTime = currentProcess.StartTime.ToUniversalTime();
        result.General.UpTime = DateTime.UtcNow - startTime;

        return await Task.FromResult(result);
    }

    public async Task<IEnumerable<AgentModel>> GetAgents()
    {
        var agents = await DataLayer.GetAgents();
        var result = agents.Adapt<IEnumerable<AgentModel>>().ToList();
        foreach (var item in result)
        {
            if (item.NotSeenSpan.TotalHours <= 24)
            {
                item.Status = 1;
                item.StatusTitle = "Online";
            }
            else if (item.NotSeenSpan.TotalHours is > 24 and <= 72)
            {
                item.Status = 2;
                item.StatusTitle = "Warning";
            }
            else
            {
                item.Status = 3;
                item.StatusTitle = "Error";
            }
        }

        return result;
    }

    public async Task<ServiceHealthCheckResponse> HealthCheck()
    {
        var serviceUnavailable = false;

        var scheduler = await SchedulerUtil.IsHealthyAsync();
        if (!scheduler) { serviceUnavailable = true; }

        var database = false;
        try
        {
            await DataLayer.HealthCheck();
            database = true;
        }
        catch (Exception ex)
        {
            serviceUnavailable = true;
            Logger.LogError(ex, "database health check failed");
        }

        bool? cluster = null;
        var clusterNotRelevant = false;
        string clusterDescription;
        if (AppSettings.Cluster.Clustering)
        {
            var util = ServiceProvider.GetRequiredService<ClusterUtil>();
            cluster = await util.HealthCheck();

            if (cluster.GetValueOrDefault())
            {
                clusterDescription = "healthy";
            }
            else
            {
                clusterDescription = "unhealthy";
                serviceUnavailable = true;
            }
        }
        else
        {
            clusterNotRelevant = true;
            clusterDescription = "[clustering not enabled, skip health check]";
        }

        var response = new ServiceHealthCheckResponse
        {
            Scheduler = new HealthCheckResponse { IsHealthy = scheduler, Title = scheduler ? "healthy" : "unhealthy" },
            Database = new HealthCheckResponse { IsHealthy = database, Title = database ? "healthy" : "unhealthy" },
            Cluster = new HealthCheckResponse { IsHealthy = cluster ?? true, Title = clusterDescription, NotRelevant = clusterNotRelevant }
        };

        if (serviceUnavailable)
        {
            throw new RestServiceUnavailableException(response);
        }

        return response;
    }

    public async Task<List<string>> GetCalendars()
    {
        var scheduler = await GetScheduler();
        var list = (await scheduler.QueryCalendarNames(new Quartz.CalendarQuery { Take = PagedQuery.All })).Items;
        return list.ToList();
    }

    public async Task HaltScheduler()
    {
        var audit = GetAuditSecurityMessage("scheduler was halted by user", true);
        if (audit == null || audit.IsAnonymous)
        {
            AuditSecuritySafe("scheduler was trying to halted by anonymous user. action aborted", isWarning: true);
            throw new RestForbiddenException("halt scheduler is not allowed to anonymous user/api");
        }
        else
        {
            AuditSecuritySafe(audit);
        }

        await SchedulerUtil.Stop();
        if (AppSettings.Cluster.Clustering)
        {
            var util = ServiceProvider.GetRequiredService<ClusterUtil>();
            await util.StopScheduler();
        }
    }

    public async Task StartScheduler()
    {
        var audit = GetAuditSecurityMessage("scheduler was started by user", true);
        if (audit == null || audit.IsAnonymous)
        {
            AuditSecuritySafe("scheduler was trying to start by anonymous user. action aborted", isWarning: true);
            throw new RestForbiddenException("start scheduler is not allowed to anonymous user/api");
        }
        else
        {
            AuditSecuritySafe(audit);
        }

        await SchedulerUtil.Start();
        if (AppSettings.Cluster.Clustering)
        {
            var util = ServiceProvider.GetRequiredService<ClusterUtil>();
            await util.StartScheduler();
        }
    }

    public async Task<LoginResponse> Login(LoginRequest request)
    {
        if (AppSettings.Authentication.NoAuthontication)
        {
            throw new RestConflictException("login service is not available when authentication mode is disabled (AllAnonymous)");
        }

        if (string.IsNullOrWhiteSpace(request.Username))
        {
            throw new RestValidationException("username", "username is required");
        }

        if (string.IsNullOrWhiteSpace(request.Password))
        {
            throw new RestValidationException("password", "password is required");
        }

        var userData = Resolve<IUserData>();
        var user = await userData.GetUserIdentity(request.Username);
        if (user == null)
        {
            AuditSecuritySafe($"login fail with not exists username '{request.Username}'", isWarning: true);
            throw new RestValidationException("username", $"user with username '{request.Username}' not exists", ErrorCodes.User.UsernameNotExists);
        }

        var role = (await userData.GetUserRole(user.Id)) ?? RoleHelper.DefaultRole;
        user.Role = role;

        var verify = HashUtil.VerifyHash(request.Password, user.Password, user.Salt);
        if (!verify)
        {
            AuditSecuritySafe($"user '{user.Fullname}' try to login with username '{request.Username}' and with wrong password", isWarning: true);
            throw new RestValidationException("password", "wrong password", ErrorCodes.User.WrongPassword);
        }

        AuditSecuritySafe($"user '{user.Fullname}' with username '{request.Username}' and role '{role}' successfully login");

        var token = HashUtil.CreateToken(user);
        var result = new LoginResponse
        {
            Role = role,
            Token = token,
            FirstName = user.GivenName,
            LastName = user.Surname,
        };

        return result;
    }

    public async Task<PagingResponse<SecurityAuditModel>> GetSecurityAudits(SecurityAuditsFilter request)
    {
        var query = DataLayer.GetSecurityAudits(request);
        var data = await query.ProjectToWithPagingAsync<SecurityAudit, SecurityAuditModel>(Mapper, request);
        var result = new PagingResponse<SecurityAuditModel>(data);
        return result;
    }

    public IEnumerable<WorkingHoursModel> GetDefaultWorkingHours()
    {
        if (WorkingHours.Calendars.Count == 0) { throw new RestNotFoundException("no working hours found in settings file"); }

        var result = new List<WorkingHoursModel>();
        foreach (var item in WorkingHours.Calendars)
        {
            result.Add(MapWorkingHours(item));
        }

        return result;
    }

    public static string GetManifest(string manifestName)
    {
        if (!Manifest.All.TryGetValue(manifestName, out var manifest))
        {
            throw new RestNotFoundException($"manifest '{manifestName}' could not be found");
        }

        return manifest;
    }

    public WorkingHoursModel GetWorkingHours(string calendar)
    {
        if (!CalendarInfo.Contains(calendar))
        {
            throw new RestNotFoundException($"calendar '{calendar}' not found");
        }

        var cal =
            WorkingHours.GetCalendar(calendar) ??
            throw new RestNotFoundException($"working hours for calendar '{calendar}' not defined. planar will use default working hours");

        var result = MapWorkingHours(cal);
        return result;
    }

    private WorkingHoursModel MapWorkingHours(WorkingHoursCalendar cal)
    {
        var result = new WorkingHoursModel { CalendarName = cal.CalendarName };
        foreach (var d in cal.Days)
        {
            var dayModel = new WorkingHoursDayModel
            {
                DayOfWeek = d.DayOfWeek ?? string.Empty,
                Scopes = Mapper.Map<List<WorkingHourScopeModel>>(d.DefaultScopes ? cal.DefaultScopes : d.Scopes)
            };

            result.Days.Add(dayModel);
        }

        return result;
    }

    private string? MaskSecret(string? value)
    {
        const string secret = "********";

        if (UserRole == Roles.Administrator) { return value; }
        if (value == null) { return null; }
        return secret;
    }

    private static string? ServiceVersion
    {
        get
        {
            var versionString = Assembly.GetEntryAssembly()
                                   ?.GetCustomAttribute<AssemblyFileVersionAttribute>()
                                   ?.Version;
            return versionString;
        }
    }
}