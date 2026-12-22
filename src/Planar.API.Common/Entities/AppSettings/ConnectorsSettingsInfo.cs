using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Planar.API.Common.Entities;

public class ConnectorsSettingsInfo
{
    public SmtpConnectorSettingsInfo? Smtp { get; set; }
    public RestConnectorSettingsInfo? Rest { get; set; }
    public TeamsConnectorSettingsInfo? Teams { get; set; }
    public TwilioSmsConnectorSettingsInfo? TwilioSms { get; set; }
    public RedisConnectorSettingsInfo? Redis { get; set; }
    public TelegramConnectorSettingsInfo? Telegram { get; set; }
    public RabbitMqConnectorSettingsInfo? RabbitMq { get; set; }
}

public enum ImageMode
{
    Embedded,
    Internal,
    External
}

public class RabbitMqSslSettingsInfo
{
    public bool Enable { get; set; }
    public required string PolicyErrors { get; set; }
    public string? CertPassphrase { get; set; }
    public string? CertPath { get; set; }
}

public class RabbitMqEndpointInfo
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; }
}

public class SmtpConnectorSettingsInfo
{
    public string? FromAddress { get; set; }
    public string? FromName { get; set; }
    public required string Host { get; set; }
    public int Port { get; set; }
    public bool UseSsl { get; set; }
    public bool UseDefaultCredentials { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public ImageMode HtmlImageMode { get; set; }
    public string? HtmlImageInternalBaseUrl { get; set; }
}

public class RestConnectorSettingsInfo
{
    public string? DefaultUrl { get; set; }
}

public class TeamsConnectorSettingsInfo
{
    public string? DefaultUrl { get; set; }
}

public class TwilioSmsConnectorSettingsInfo
{
    public required string AccountSid { get; set; }
    public required string AuthToken { get; set; }
    public required string FromNumber { get; set; }
    public string? DefaultPhonePrefix { get; set; }
}

public class RedisConnectorSettingsInfo
{
    public ReadOnlyCollection<string> Endpoints { get; set; } = [];
    public string? Password { get; set; }
    public string? User { get; set; }
    public ushort Database { get; set; }
    public string? ServiceName { get; set; }
    public string? StreamName { get; set; }
    public int StreamSize { get; set; }
    public string? PubSubChannel { get; set; }
    public bool Ssl { get; set; }
}

public class RabbitMqConnectorSettingsInfo
{
    public required string Password { get; set; }
    public required string Username { get; set; }
    public string? VirtualHost { get; set; }
    public string? Exchange { get; set; }
    public string? RoutingKey { get; set; }
    public RabbitMqSslSettingsInfo? Ssl { get; set; }
    public List<RabbitMqEndpointInfo> Endpoints { get; set; } = [];
}

public class TelegramConnectorSettingsInfo
{
    public string? DefaultBotToken { get; set; }
    public string? DefaultChatId { get; set; }
}