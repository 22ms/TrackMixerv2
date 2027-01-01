using System.Diagnostics;
using System.Text.Json;

namespace TrackMixerv2;

public static class TrackMetadataStore
{
    private static readonly SemaphoreSlim PersistGate = new(1, 1);
    private static long _latestSnapshot;

    public static void UpdateEntry(Dictionary<string, TrackMetadata> metadata, string path, double rating, IReadOnlyList<double> sliders)
    {
        var slidersCopy = new List<double>(sliders);
        lock (AppState.TrackMetadataLock)
        {
            if (metadata.TryGetValue(path, out TrackMetadata? existing))
            {
                existing.Rating = rating;
                existing.Sliders = slidersCopy;
            }
            else
            {
                metadata.Add(path, new TrackMetadata(rating, slidersCopy));
            }
        }

        PlaylistIndexCache.InvalidateRating();
        FileTimeCache.Remove(path);
    }

    public static void RemoveEntry(Dictionary<string, TrackMetadata> metadata, string path)
    {
        lock (AppState.TrackMetadataLock)
            metadata.Remove(path);

        PlaylistIndexCache.InvalidateRating();
        FileTimeCache.Remove(path);
    }

    /// <summary>False while the file's drive is not connected: the clip is probably still on it.</summary>
    internal static bool IsGone(string path) =>
        !File.Exists(path) && Directory.Exists(Path.GetPathRoot(path));

    public static bool TryGetOrRelink(
        Dictionary<string, TrackMetadata> metadata,
        string path,
        out TrackMetadata? entry,
        out bool relinked)
    {
        relinked = false;
        lock (AppState.TrackMetadataLock)
        {
            if (metadata.TryGetValue(path, out entry))
                return true;
        }

        string stem = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(stem))
        {
            entry = null;
            return false;
        }

        List<(string key, TrackMetadata value)> candidates;
        lock (AppState.TrackMetadataLock)
        {
            candidates = metadata
                .Where(pair => string.Equals(Path.GetFileNameWithoutExtension(pair.Key), stem, StringComparison.OrdinalIgnoreCase))
                .Select(pair => (pair.Key, pair.Value))
                .ToList();
        }

        if (candidates.Count == 0)
        {
            entry = null;
            return false;
        }

        var stale = candidates.Where(c => IsGone(c.key)).ToList();
        if (stale.Count != 1)
        {
            entry = null;
            return false;
        }

        (string staleKey, TrackMetadata staleValue) = stale[0];
        lock (AppState.TrackMetadataLock)
        {
            if (metadata.TryGetValue(path, out entry))
                return true;

            if (!metadata.Remove(staleKey))
            {
                entry = null;
                return false;
            }

            metadata[path] = staleValue;
            entry = staleValue;
        }

        relinked = true;
        PlaylistIndexCache.InvalidateRating();
        FileTimeCache.Remove(staleKey);
        return true;
    }

    public static bool RelinkStaleEntries(
        Dictionary<string, TrackMetadata> metadata,
        IReadOnlyList<string> liveVideoPaths)
    {
        List<string> staleKeys;
        lock (AppState.TrackMetadataLock)
        {
            staleKeys = metadata
                .Where(pair => pair.Value.Rating > 0)
                .Select(pair => pair.Key)
                .ToList();
        }

        staleKeys = staleKeys.Where(IsGone).ToList();
        if (staleKeys.Count == 0 || liveVideoPaths.Count == 0)
            return false;

        var liveByStem = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (string livePath in liveVideoPaths)
        {
            string stem = Path.GetFileNameWithoutExtension(livePath);
            if (string.IsNullOrWhiteSpace(stem))
                continue;

            if (!liveByStem.TryGetValue(stem, out List<string>? list))
            {
                list = [];
                liveByStem[stem] = list;
            }
            list.Add(livePath);
        }

        var staleByStem = staleKeys
            .GroupBy(key => Path.GetFileNameWithoutExtension(key), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        bool changed = false;
        lock (AppState.TrackMetadataLock)
        {
            foreach (var (stem, keys) in staleByStem)
            {
                if (keys.Count != 1)
                    continue;
                if (!liveByStem.TryGetValue(stem, out List<string>? targets) || targets.Count != 1)
                    continue;

                string staleKey = keys[0];
                string targetPath = targets[0];
                if (metadata.ContainsKey(targetPath))
                    continue;
                if (!metadata.TryGetValue(staleKey, out TrackMetadata? value))
                    continue;

                metadata.Remove(staleKey);
                metadata[targetPath] = value;
                changed = true;
            }
        }

        return changed;
    }

    public static async Task PersistAsync(Dictionary<string, TrackMetadata> metadata, string jsonPath)
    {
        // Snapshot on the caller's thread so nothing can mutate the dictionary mid-serialize.
        string json;
        long snapshot;
        lock (AppState.TrackMetadataLock)
        {
            json = JsonSerializer.Serialize(metadata, AppJsonContext.Shared.DictionaryStringTrackMetadata);
            snapshot = ++_latestSnapshot;
        }

        await PersistGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // A newer snapshot is queued behind this one; writing this would be wasted work.
            if (snapshot < Interlocked.Read(ref _latestSnapshot))
                return;

            await AtomicFile.WriteAllTextAsync(jsonPath, json).ConfigureAwait(false);
        }
        finally
        {
            PersistGate.Release();
        }
    }

    /// <summary>
    /// Never throws. An unreadable file is moved aside (see <see cref="AtomicFile.Quarantine"/>)
    /// rather than silently replaced by the next save.
    /// </summary>
    public static Dictionary<string, TrackMetadata> Load(string jsonPath)
    {
        var result = new Dictionary<string, TrackMetadata>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(jsonPath))
            return result;

        try
        {
            string json = File.ReadAllText(jsonPath);
            if (string.IsNullOrWhiteSpace(json))
                return result;

            var loaded = JsonSerializer.Deserialize(json, AppJsonContext.Shared.DictionaryStringTrackMetadata);
            if (loaded == null)
                return result;

            foreach (var (path, entry) in loaded)
            {
                if (entry == null)
                    continue;
                entry.Sliders ??= new List<double>();
                result.TryAdd(path, entry);
            }

            return result;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            try
            {
                Trace.WriteLine($"Track metadata unreadable, moved to {AtomicFile.Quarantine(jsonPath)}: {ex.Message}");
            }
            catch (IOException)
            {
            }

            return result;
        }
    }
}
