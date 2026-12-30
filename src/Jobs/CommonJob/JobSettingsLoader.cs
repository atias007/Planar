using System.Collections.Generic;
using System.Linq;

namespace Planar.Common;

internal static class JobSettingsLoader
{
    public static IDictionary<string, string?> LoadJobSettings(string? jobPath, Dictionary<string, string?> globalSettings, IEnumerable<string>? globalSettingsKeys)
    {
        // Load job global config
        var filteredSettings = FilterGlobalSettings(globalSettings, globalSettingsKeys);
        return filteredSettings;
    }

    private static Dictionary<string, string?> FilterGlobalSettings(Dictionary<string, string?> globalSettings, IEnumerable<string>? globalSettingsKeys)
    {
        if (globalSettingsKeys == null) { return globalSettings; }
        if (!globalSettingsKeys.Any()) { return []; }

        var final = new Dictionary<string, string?>();
        foreach (var key in globalSettingsKeys)
        {
            if (globalSettings.TryGetValue(key, out var value))
            {
                final.Add(key, value);
            }
        }
        return final;
    }
}