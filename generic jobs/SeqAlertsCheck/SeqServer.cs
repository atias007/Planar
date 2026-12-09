using Microsoft.Extensions.Configuration;
using System.Globalization;
using System.Net.Http.Json;

namespace SeqAlertsCheck;

#pragma warning disable SA1313 // Parameter names should begin with lower-case letter
#pragma warning disable SA1402 // File may only contain a single type
internal record TimeGroupingEntity(string TimeGrouping);
#pragma warning restore SA1402 // File may only contain a single type
#pragma warning restore SA1313 // Parameter names should begin with lower-case letter

internal sealed class SeqServer : SeqServerInfo, IDisposable
{
    private readonly HttpClient _client;

    public SeqServer(IConfiguration configuration)
    {
        Url = configuration.GetSection("server:url").Value ?? string.Empty;
        ApiKey = configuration.GetSection("server:api key").Value ?? string.Empty;
        _client = new()
        {
            BaseAddress = new Uri(Url),
        };

        if (!string.IsNullOrWhiteSpace(ApiKey))
        {
            _client.DefaultRequestHeaders.Add("X-Seq-ApiKey", ApiKey);
        }
    }

    public async Task<IEnumerable<AlertState>> GetAlerts()
    {
        const string path = "/api/alertstate";
        var response = await _client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<IEnumerable<AlertState>>() ?? [];
        return result;
    }

    public async Task<TimeSpan?> GetTimeGrouping(string key)
    {
        var path = $"/api/alerts/{key}";
        var response = await _client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<TimeGroupingEntity>();
        if (result == null) { return null; }
        if (!TimeSpan.TryParse(result.TimeGrouping, CultureInfo.CurrentCulture, out var ts)) { return null; }
        return ts;
    }

    public void Dispose()
    {
        _client.Dispose();
    }
}