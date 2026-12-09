namespace SeqAlertsCheck;

internal class SeqServerInfo
{
    public string Url { get; set; } = string.Empty;
    public string? ApiKey { get; set; }
    public bool IsEmpty => string.IsNullOrWhiteSpace(Url);
}
