using AutoMapper;
using Planar.API.Common.Entities;
using Planar.Common;
using Planar.Service.Calendars;
using Planar.Service.Model;

namespace Planar.Service.MapperProfiles;

internal class ServiceProfiler : Profile
{
    public ServiceProfiler()
    {
        CreateMap<SecurityAudit, SecurityAuditModel>();
        CreateMap<GeneralSettings, GeneralSettingsInfo>();
        CreateMap<DatabaseSettings, DatabaseSettingsInfo>();
        CreateMap<AuthenticationSettings, AuthenticationSettingsInfo>();
        CreateMap<ClusterSettings, ClusterSettingsInfo>();
        CreateMap<MonitorSettings, MonitorSettingsInfo>();
        CreateMap<RetentionSettings, RetentionSettingsInfo>();
        CreateMap<ProtectionSettings, ProtectionSettingsInfo>();

        CreateMap<SmtpConnectorSettings, SmtpConnectorSettingsInfo>();
        CreateMap<RestConnectorSettings, RestConnectorSettingsInfo>();
        CreateMap<TeamsConnectorSettings, TeamsConnectorSettingsInfo>();
        CreateMap<TwilioSmsConnectorSettings, TwilioSmsConnectorSettingsInfo>();
        CreateMap<RedisConnectorSettings, RedisConnectorSettingsInfo>();
        CreateMap<TelegramConnectorSettings, TelegramConnectorSettingsInfo>();
        CreateMap<RabbitMqConnectorSettings, RabbitMqConnectorSettingsInfo>();

        CreateMap<RabbitMqSslSettings, RabbitMqSslSettingsInfo>();
        CreateMap<RabbitMqEndpoint, RabbitMqEndpointInfo>();

        CreateMap<WorkingHourScope, WorkingHourScopeModel>();
    }
}