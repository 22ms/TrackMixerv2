using System.Diagnostics;
using System.Text.Json;

namespace TrackMixerv2;

public static class LocalSettingsStore
{
    public static class Keys
    {
        public const string RecentVideosJson = "RecentVideosJson";
        public const string SuppressRootFolderPrompt = "SuppressRootFolderPrompt";
        public const string DoubleClickOnNewTab = "DoubleClickOnNewTab";
        public const string DragAndDropOnNewTab = "DragAndDropOnNewTab";
        public const string SkipSeconds = "SkipSeconds";
        public const string FineSkipSeconds = "FineSkipSeconds";
        // Legacy global multiplier; kept as the default for the per-slider keys below.
        public const string SliderWheelSpeed = "SliderWheelSpeed";
        public const string VolumeSliderStepSize = "VolumeSliderStepSize";
        public const string RatingSliderStepSize = "RatingSliderStepSize";
        public const string ProgressSliderStepSize = "ProgressSliderStepSize";
        public const string SpeedBoostRate = "SpeedBoostRate";
        public const string SpeedSlowRate = "SpeedSlowRate";
        public const string TransportRatesJson = "TransportRatesJson";
        public const string SidePanelCollapsed = "SidePanelCollapsed";
        public const string ControlBarUnpinned = "ControlBarUnpinned";
        public const string RootFoldersJson = "RootFoldersJson";
        public const string LicenseAccepted = "LicenseAccepted";
        public const string ExportFolder = "ExportFolder";
        public const string ExportSizeMB = "ExportSizeMB";
    }

    public const int DefaultSkipSeconds = 5;
    public const int DefaultFineSkipSeconds = 1;
    public const int DefaultSliderStepSize = 2;
    public const double DefaultSpeedBoostRate = 2.0;
    public const double DefaultSpeedSlowRate = 0.25;

    private static readonly object Lock = new();
    private static Dictionary<string, object>? cache;

    public const string JsonPathEnvVar = "TRACKMIXER_LOCAL_SETTINGS_PATH";

    public static string JsonPath =>
        AppPaths.ResolveDataFilePath(
            Environment.GetEnvironmentVariable(JsonPathEnvVar),
            "local_settings.json");

    public static void ResetCache()
    {
        lock (Lock)
            cache = null;
    }

    public static bool ContainsKey(string key)
    {
        lock (Lock)
            return GetOrLoadCacheLocked().ContainsKey(key);
    }

    public static bool GetBool(string key, bool defaultValue = false)
    {
        if (!TryGetValue(key, out object? value) || value == null)
            return defaultValue;

        return value switch
        {
            bool b => b,
            string s when bool.TryParse(s, out bool parsed) => parsed,
            _ => defaultValue,
        };
    }

    public static string? GetString(string key, string? defaultValue = null)
    {
        if (!TryGetValue(key, out object? value) || value == null)
            return defaultValue;

        return value switch
        {
            string s => s,
            _ => value.ToString(),
        };
    }

    public static int GetInt(string key, int defaultValue = 0)
    {
        if (!TryGetValue(key, out object? value) || value == null)
            return defaultValue;

        return value switch
        {
            int i => i,
            long l => (int)Math.Clamp(l, int.MinValue, int.MaxValue),
            string s when int.TryParse(s, out int parsed) => parsed,
            _ => defaultValue,
        };
    }

    public static int GetSkipSeconds(int defaultValue = DefaultSkipSeconds) =>
        Math.Max(1, GetInt(Keys.SkipSeconds, defaultValue));

    public static void SetSkipSeconds(int seconds) =>
        Set(Keys.SkipSeconds, Math.Max(1, seconds));

    public static int GetFineSkipSeconds() =>
        Math.Max(1, GetInt(Keys.FineSkipSeconds, DefaultFineSkipSeconds));

    public static void SetFineSkipSeconds(int seconds) =>
        Set(Keys.FineSkipSeconds, Math.Max(1, seconds));

    public static int GetSliderStepSize(string key) =>
        Math.Max(1, GetInt(key, GetInt(Keys.SliderWheelSpeed, DefaultSliderStepSize)));

    public static void SetSliderStepSize(string key, int stepSize) =>
        Set(key, Math.Max(1, stepSize));

    public static double GetSpeedBoostRate(double defaultValue = DefaultSpeedBoostRate) =>
        PlaybackRates.NormalizeBoostRate(GetDouble(Keys.SpeedBoostRate, defaultValue));

    public static void SetSpeedBoostRate(double rate) =>
        Set(Keys.SpeedBoostRate, PlaybackRates.NormalizeBoostRate(rate));

    public static double GetSpeedSlowRate(double defaultValue = DefaultSpeedSlowRate) =>
        PlaybackRates.NormalizeSlowRate(GetDouble(Keys.SpeedSlowRate, defaultValue));

    public static void SetSpeedSlowRate(double rate) =>
        Set(Keys.SpeedSlowRate, PlaybackRates.NormalizeSlowRate(rate));

    public static IReadOnlyList<double> GetTransportRates()
    {
        if (!ContainsKey(Keys.TransportRatesJson))
            return PlaybackRates.Defaults.ToArray();

        try
        {
            string? json = GetString(Keys.TransportRatesJson);
            if (string.IsNullOrWhiteSpace(json))
                return PlaybackRates.Defaults.ToArray();

            var parsed = JsonSerializer.Deserialize(json, AppJsonContext.Shared.ListDouble);
            return PlaybackRates.SanitizeTransportRates(parsed);
        }
        catch
        {
            return PlaybackRates.Defaults.ToArray();
        }
    }

    public static void SetTransportRates(IEnumerable<double> rates)
    {
        IReadOnlyList<double> sanitized = PlaybackRates.SanitizeTransportRates(rates);
        Set(Keys.TransportRatesJson, JsonSerializer.Serialize(sanitized.ToList(), AppJsonContext.Shared.ListDouble));
    }

    public static void ResetTransportRates()
    {
        lock (Lock)
        {
            GetOrLoadCacheLocked().Remove(Keys.TransportRatesJson);
            PersistLocked();
        }
    }

    public static IReadOnlyList<string> GetRootFolders()
    {
        if (!ContainsKey(Keys.RootFoldersJson))
            return Array.Empty<string>();

        try
        {
            string? json = GetString(Keys.RootFoldersJson);
            if (string.IsNullOrWhiteSpace(json))
                return Array.Empty<string>();

            var parsed = JsonSerializer.Deserialize(json, AppJsonContext.Shared.ListString);
            return parsed ?? (IReadOnlyList<string>)Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public static void SetRootFolders(IEnumerable<string> folders) =>
        Set(Keys.RootFoldersJson, JsonSerializer.Serialize(folders.ToList(), AppJsonContext.Shared.ListString));

    public static double GetDouble(string key, double defaultValue = 0)
    {
        if (!TryGetValue(key, out object? value) || value == null)
            return defaultValue;

        return value switch
        {
            double d => d,
            float f => f,
            int i => i,
            long l => l,
            string s when double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsed) => parsed,
            _ => defaultValue,
        };
    }

    public static void SetBool(string key, bool value) => Set(key, value);

    public static void SetString(string key, string value) => Set(key, value);

    public static void Set(string key, object value)
    {
        lock (Lock)
        {
            GetOrLoadCacheLocked()[key] = value;
            PersistLocked();
        }
    }

    private static bool TryGetValue(string key, out object? value)
    {
        lock (Lock)
            return GetOrLoadCacheLocked().TryGetValue(key, out value);
    }

    private static Dictionary<string, object> GetOrLoadCacheLocked()
    {
        if (cache == null)
            cache = LoadFromDisk();
        return cache;
    }

    /// <summary>
    /// An unreadable file is moved aside instead of being overwritten by the next Set,
    /// which would otherwise reset every preference and keybind to its default.
    /// </summary>
    private static Dictionary<string, object> LoadFromDisk()
    {
        var loaded = new Dictionary<string, object>(StringComparer.Ordinal);
        string path = JsonPath;
        if (!File.Exists(path))
            return loaded;

        try
        {
            string text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text))
                return loaded;

            using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException("The settings are not a JSON object.");

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                JsonElement value = property.Value;
                loaded[property.Name] = value.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Number when value.TryGetInt64(out long integer) => integer,
                    JsonValueKind.Number => value.GetDouble(),
                    _ => value.ToString(),
                };
            }

            return loaded;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or OverflowException)
        {
            try
            {
                Trace.WriteLine($"Settings unreadable, moved to {AtomicFile.Quarantine(path)}: {ex.Message}");
            }
            catch (IOException)
            {
            }

            return new Dictionary<string, object>(StringComparer.Ordinal);
        }
    }

    private static void PersistLocked() =>
        AtomicFile.WriteAllText(JsonPath, JsonSerializer.Serialize(cache!, AppJsonContext.Shared.DictionaryStringObject));
}
