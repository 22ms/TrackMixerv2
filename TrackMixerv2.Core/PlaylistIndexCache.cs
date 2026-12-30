namespace TrackMixerv2;

public sealed class PlaylistIndex
{
    public required IReadOnlyList<string> OrderedPaths { get; init; }
    public required Dictionary<string, int> PathToIndex { get; init; }

    public bool TryGetIndex(string path, out int index) =>
        PathToIndex.TryGetValue(path, out index);
}

public static class PlaylistIndexCache
{
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, PlaylistIndex> ChronoIndexes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, PlaylistIndex> RatingIndexes = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> RelinkedScopes = new(StringComparer.OrdinalIgnoreCase);

    public static void Clear()
    {
        lock (CacheLock)
        {
            ChronoIndexes.Clear();
            RatingIndexes.Clear();
            RelinkedScopes.Clear();
        }

        FileTimeCache.Clear();
    }

    public static void InvalidateChrono(string rootFolder)
    {
        string normalized = NormalizeKey(rootFolder);
        lock (CacheLock)
        {
            foreach (string key in ChronoIndexes.Keys.ToList())
            {
                if (KeyContainsFolder(key, normalized))
                    ChronoIndexes.Remove(key);
            }
        }
    }

    public static void InvalidateChrono(IReadOnlyList<string> rootFolders)
    {
        string key = ChronoKey(rootFolders);
        lock (CacheLock)
            ChronoIndexes.Remove(key);
    }

    public static void InvalidateRating()
    {
        lock (CacheLock)
            RatingIndexes.Clear();
    }

    public static void NotifyMediaOpened(string filePath, bool subfolderOnly)
    {
        IReadOnlyList<string> scope = ResolveNotificationScope(filePath, subfolderOnly);
        if (scope.Count == 0)
            return;

        string key = ChronoKey(scope);
        lock (CacheLock)
        {
            if (!ChronoIndexes.TryGetValue(key, out PlaylistIndex? index))
                return;

            if (!index.PathToIndex.ContainsKey(filePath))
                ChronoIndexes.Remove(key);
        }
    }

    public static void NotifyMediaDeleted(string filePath)
    {
        lock (CacheLock)
        {
            foreach (string key in ChronoIndexes.Where(entry => entry.Value.PathToIndex.ContainsKey(filePath)).Select(entry => entry.Key).ToList())
                ChronoIndexes.Remove(key);
        }

        InvalidateRating();
        FileTimeCache.Remove(filePath);
    }

    public static PlaylistIndex GetChrono(string rootFolder) =>
        GetChrono([rootFolder]);

    // Indexes are built outside CacheLock: a scan of a large or sleeping drive must not block
    // the UI thread, which also takes the lock. Two concurrent builds just race to the same result.
    public static PlaylistIndex GetChrono(IReadOnlyList<string> rootFolders)
    {
        IReadOnlyList<string> normalized = NormalizeFolders(rootFolders);
        if (normalized.Count == 0)
            return CreateIndex([]);

        string key = ChronoKeyFromNormalized(normalized);
        lock (CacheLock)
        {
            if (ChronoIndexes.TryGetValue(key, out PlaylistIndex? cached))
                return cached;
        }

        PlaylistIndex built = BuildChronoIndex(normalized);
        lock (CacheLock)
            ChronoIndexes[key] = built;
        return built;
    }

    public static PlaylistIndex GetRating(string rootFolder, TimeSpan window) =>
        GetRating([rootFolder], window);

    /// <summary>Clips created within <paramref name="window"/> (e.g. the last 30 days), best rated first.</summary>
    public static PlaylistIndex GetRating(IReadOnlyList<string> rootFolders, TimeSpan window)
    {
        IReadOnlyList<string> normalized = NormalizeFolders(rootFolders);
        if (normalized.Count == 0)
            return CreateIndex([]);

        string key = RatingKey(normalized, window);
        lock (CacheLock)
        {
            if (RatingIndexes.TryGetValue(key, out PlaylistIndex? cached))
                return cached;
        }

        PlaylistIndex built = BuildRatingIndex(normalized, DateTime.Now - window);
        lock (CacheLock)
            RatingIndexes[key] = built;
        return built;
    }

    public static PlaylistIndex GetChronoOrRebuild(string rootFolder, string currentFile) =>
        GetChronoOrRebuild([rootFolder], currentFile);

    public static PlaylistIndex GetChronoOrRebuild(IReadOnlyList<string> rootFolders, string currentFile)
    {
        IReadOnlyList<string> normalized = NormalizeFolders(rootFolders);
        if (normalized.Count == 0)
            return CreateIndex([]);

        if (!string.IsNullOrWhiteSpace(currentFile) && !File.Exists(currentFile))
        {
            InvalidateChrono(normalized);
            return GetChrono(normalized);
        }

        PlaylistIndex index = GetChrono(normalized);
        if (index.TryGetIndex(currentFile, out _))
            return index;

        if (!File.Exists(currentFile) || !normalized.Any(root => Helper.PathIsUnderDirectory(currentFile, root)))
            return index;

        InvalidateChrono(normalized);
        return GetChrono(normalized);
    }

    private static IReadOnlyList<string> ResolveNotificationScope(string filePath, bool subfolderOnly)
    {
        if (subfolderOnly)
        {
            string? dir = Path.GetDirectoryName(filePath);
            return string.IsNullOrWhiteSpace(dir) ? [] : [dir];
        }

        return AppState.ROOT_FOLDERS ?? (IReadOnlyList<string>)[];
    }

    private static string ChronoKey(IReadOnlyList<string> rootFolders) =>
        ChronoKeyFromNormalized(NormalizeFolders(rootFolders));

    private static string ChronoKeyFromNormalized(IReadOnlyList<string> normalizedFolders) =>
        string.Join('\0', normalizedFolders);

    private static string RatingKey(IReadOnlyList<string> normalizedFolders, TimeSpan window) =>
        ChronoKeyFromNormalized(normalizedFolders) + "|" + window.Ticks;

    private static bool KeyContainsFolder(string key, string normalizedFolder) =>
        key.Split('\0').Any(part => string.Equals(part, normalizedFolder, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<string> NormalizeFolders(IReadOnlyList<string> rootFolders)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(rootFolders.Count);
        foreach (string folder in rootFolders)
        {
            if (string.IsNullOrWhiteSpace(folder))
                continue;

            string normalized = NormalizeKey(folder);
            if (seen.Add(normalized))
                result.Add(normalized);
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    private static string NormalizeKey(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static PlaylistIndex BuildChronoIndex(IReadOnlyList<string> rootFolders)
    {
        // A root at a drive letter contains folders like "System Volume Information" that
        // throw UnauthorizedAccessException; skip those instead of failing the whole scan.
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<(string path, DateTime created)>();
        foreach (string rootFolder in rootFolders)
        {
            if (!Directory.Exists(rootFolder))
                continue;

            foreach (FileInfo fi in new DirectoryInfo(rootFolder).EnumerateFiles("*", options))
            {
                string path = fi.FullName;
                if (!Helper.IsSupportedVideoPath(path) || !seen.Add(path))
                    continue;

                DateTime effective = FileTimeCache.Record(path, fi.CreationTime, fi.LastWriteTime);
                entries.Add((path, effective));
            }
        }

        var ordered = entries
            .OrderBy(entry => entry.created)
            .ThenBy(entry => entry.path, StringComparer.OrdinalIgnoreCase)
            .Select(entry => entry.path)
            .ToList();

        return CreateIndex(ordered);
    }

    private static PlaylistIndex BuildRatingIndex(IReadOnlyList<string> rootFolders, DateTime afterThis)
    {
        string scopeKey = ChronoKeyFromNormalized(rootFolders);
        bool shouldTryRelink;
        lock (CacheLock)
            shouldTryRelink = RelinkedScopes.Add(scopeKey);

        if (shouldTryRelink)
        {
            bool hasMissingRated;
            lock (AppState.TrackMetadataLock)
                hasMissingRated = AppState.TRACK_METADATA.Any(pair => pair.Value.Rating > 0 && TrackMetadataStore.IsGone(pair.Key));

            if (hasMissingRated)
            {
                PlaylistIndex chrono = GetChrono(rootFolders);
                if (TrackMetadataStore.RelinkStaleEntries(AppState.TRACK_METADATA, chrono.OrderedPaths))
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await TrackMetadataStore.PersistAsync(AppState.TRACK_METADATA, AppState.TrackMetadataJson)
                                .ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                    });
                }
            }
        }

        List<(string path, double rating)> candidates;
        lock (AppState.TrackMetadataLock)
        {
            candidates = AppState.TRACK_METADATA
                .Where(pair => pair.Value.Rating > 0 && rootFolders.Any(root => Helper.PathIsUnderDirectory(pair.Key, root)))
                .Select(pair => (pair.Key, pair.Value.Rating))
                .ToList();
        }

        var matches = candidates
            .Where(entry => File.Exists(entry.path) && FileTimeCache.GetCreationTime(entry.path) > afterThis)
            .ToList();

        List<string> ordered = matches
            .OrderByDescending(entry => entry.rating)
            .ThenBy(entry => entry.path, StringComparer.OrdinalIgnoreCase)
            .Select(entry => entry.path)
            .ToList();

        return CreateIndex(ordered);
    }

    private static PlaylistIndex CreateIndex(List<string> orderedPaths)
    {
        var pathToIndex = new Dictionary<string, int>(orderedPaths.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < orderedPaths.Count; i++)
            pathToIndex[orderedPaths[i]] = i;

        return new PlaylistIndex
        {
            OrderedPaths = orderedPaths,
            PathToIndex = pathToIndex
        };
    }
}
