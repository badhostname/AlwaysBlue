// AlwaysBlue: small per-view preferences that outlive a session (the Catalog's
// view mode and order, the filter conditions), kept in viewprefs.json
// beside layout.json. A missing or unreadable file means the defaults.
using System.IO;
using System.Text.Json;
using AlwaysBlue.Helpers;

namespace AlwaysBlue.Services;

public static class ViewPrefs
{
    private static readonly object Gate = new();
    private static Dictionary<string, string>? _values;

    /// <summary>Where the preferences are kept. Tests point it at a scratch file.</summary>
    public static string StorePath { get; set; } =
        Path.Combine(Path.GetDirectoryName(PaneSplit.StorePath) ?? AppContext.BaseDirectory, "viewprefs.json");

    public static string? Get(string key)
    {
        lock (Gate) return Load().TryGetValue(key, out var v) ? v : null;
    }

    public static T GetEnum<T>(string key, T fallback) where T : struct, Enum
        => Enum.TryParse<T>(Get(key), out var v) ? v : fallback;

    public static bool GetBool(string key, bool fallback)
        => bool.TryParse(Get(key), out var v) ? v : fallback;

    public static void Set(string key, object value)
    {
        lock (Gate)
        {
            var values = Load();
            var text = value.ToString() ?? "";
            if (values.TryGetValue(key, out var old) && old == text) return;
            values[key] = text;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
                File.WriteAllText(StorePath, JsonSerializer.Serialize(values, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warn($"View preferences: could not write {StorePath} ({ex.Message})");
            }
        }
    }

    /// <summary>Forget what was read (tests, after pointing StorePath elsewhere).</summary>
    public static void Reset()
    {
        lock (Gate) _values = null;
    }

    private static Dictionary<string, string> Load()
    {
        if (_values is not null) return _values;
        try
        {
            _values = File.Exists(StorePath)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(StorePath)) ?? new()
                : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _values = new();
        }
        return _values;
    }
}
