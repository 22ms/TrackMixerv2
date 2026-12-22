namespace TrackMixerv2;

public static class RootFolderStore
{
    public static IReadOnlyList<string> Folders
    {
        get
        {
            EnsureLoaded();
            return AppState.ROOT_FOLDERS!;
        }
    }

    public static void EnsureLoaded()
    {
        if (AppState.ROOT_FOLDERS != null)
            return;

        if (UiTestBootstrap.IsEnabled || !string.IsNullOrWhiteSpace(UiTestBootstrap.RootFolder))
        {
            AppState.ROOT_FOLDERS = NormalizeAll(UiTestBootstrap.ResolveRootFoldersFromEnvironment());
            return;
        }

        if (LocalSettingsStore.ContainsKey(LocalSettingsStore.Keys.RootFoldersJson))
        {
            AppState.ROOT_FOLDERS = NormalizeAll(LocalSettingsStore.GetRootFolders());
            return;
        }

        List<string> imported = NormalizeAll(UiTestBootstrap.ResolveRootFoldersFromEnvironment());
        AppState.ROOT_FOLDERS = imported;
        if (imported.Count > 0)
            LocalSettingsStore.SetRootFolders(imported);
    }

    public static bool Add(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return false;

        EnsureLoaded();
        string normalized = Normalize(folder);
        IReadOnlyList<string> folders = AppState.ROOT_FOLDERS!;
        if (folders.Any(existing => PathsEqual(existing, normalized)))
            return false;

        AppState.ROOT_FOLDERS = [.. folders, normalized];
        Persist();
        PlaylistIndexCache.Clear();
        return true;
    }

    public static bool Remove(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return false;

        EnsureLoaded();
        string normalized = Normalize(folder);
        IReadOnlyList<string> folders = AppState.ROOT_FOLDERS!;
        string? removed = folders.FirstOrDefault(existing => PathsEqual(existing, normalized));
        if (removed == null)
            return false;

        AppState.ROOT_FOLDERS = folders.Where(existing => !ReferenceEquals(existing, removed)).ToList();
        Persist();
        PlaylistIndexCache.Clear();
        return true;
    }

    private static void Persist()
    {
        if (UiTestBootstrap.IsEnabled)
            return;

        LocalSettingsStore.SetRootFolders(AppState.ROOT_FOLDERS!);
    }

    private static List<string> NormalizeAll(IEnumerable<string> folders)
    {
        var result = new List<string>();
        foreach (string folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder))
                continue;

            string normalized = Normalize(folder);
            if (!result.Any(existing => string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase)))
                result.Add(normalized);
        }

        return result;
    }

    private static string Normalize(string folder) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    private static bool PathsEqual(string a, string normalizedB) =>
        string.Equals(Normalize(a), normalizedB, StringComparison.OrdinalIgnoreCase);
}
