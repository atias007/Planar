using System.Text.Json;

namespace SeqAlertsCheck;

#pragma warning restore SA1313 // Parameter names should begin with lower-case letter

internal class TimeGroupCache(SeqServer seqServer)
{
    private Dictionary<string, TimeGroupInfo> _cache = [];
    private bool _initialize;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private const string CacheFilename = "time_grouping_cache";

    public async Task<TimeSpan> Get(string key)
    {
        await Initialize();
        var value = await GetFromCacheOrSeq(key);
        if (value == null) { throw new InvalidDataException($"Fail to get 'TimeGrouping' from '{key}' alert"); }
        return value.Value;
    }

    private async Task Initialize()
    {
        if (_initialize) { return; }
        await _lock.WaitAsync();
        try
        {
            if (_initialize) { return; }
            await ReadFromDisk();
            _initialize = true;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task ReadFromDisk()
    {
        try
        {
            if (!File.Exists(CacheFilename)) { return; }
            var content = await File.ReadAllTextAsync(CacheFilename);
            _cache = JsonSerializer.Deserialize<Dictionary<string, TimeGroupInfo>>(content) ?? [];
        }
        catch
        {
            // *** do nothing *** //
        }
    }

    private async Task SaveToDisk()
    {
        try
        {
            var json = JsonSerializer.Serialize<Dictionary<string, TimeGroupInfo>>(_cache);
            if (json != null)
            {
                await File.WriteAllTextAsync(CacheFilename, json);
            }
        }
        catch
        {
            // *** do nothing *** //
        }
    }

    private async Task<TimeSpan?> GetFromCacheOrSeq(string key)
    {
        if (_cache.TryGetValue(key, out var info) && !info.Expire) { return info.TimeGroup; }
        await _lock.WaitAsync();

        try
        {
            if (_cache.TryGetValue(key, out info) && !info.Expire) { return info.TimeGroup; }
            var ts = await seqServer.GetTimeGrouping(key);
            if (ts == null) { return null; }
            _cache.Remove(key);
            _cache.Add(key, new TimeGroupInfo(key, ts.Value, DateTime.Now));
            await SaveToDisk();
            return ts;
        }
        finally
        {
            _lock.Release();
        }
    }
}