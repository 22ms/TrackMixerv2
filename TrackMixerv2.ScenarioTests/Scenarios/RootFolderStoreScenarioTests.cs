using TrackMixerv2;

namespace TrackMixerv2.ScenarioTests.Scenarios;

[Collection(AppStateCollection.Name)]
public sealed class RootFolderStoreScenarioTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "TrackMixerScenarioTests", Guid.NewGuid().ToString("N"));
    private readonly string? _previousProcessValue = Environment.GetEnvironmentVariable(AppPaths.RootFoldersEnvVar);
    private readonly string? _previousSettingsPath = Environment.GetEnvironmentVariable(LocalSettingsStore.JsonPathEnvVar);

    public RootFolderStoreScenarioTests()
    {
        AppState.Reset();
        Directory.CreateDirectory(_root);
        Environment.SetEnvironmentVariable(LocalSettingsStore.JsonPathEnvVar, Path.Combine(_root, "local_settings.json"));
        LocalSettingsStore.ResetCache();
        AppState.ROOT_FOLDERS = new List<string>();
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(AppPaths.RootFoldersEnvVar, _previousProcessValue);
        Environment.SetEnvironmentVariable(LocalSettingsStore.JsonPathEnvVar, _previousSettingsPath);
        LocalSettingsStore.ResetCache();
        AppState.Reset();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Add_normalizes_path_and_rejects_duplicates()
    {
        string folder = Folder("Clips");

        Assert.True(RootFolderStore.Add(folder + Path.DirectorySeparatorChar));
        Assert.Equal(Path.GetFullPath(folder), Assert.Single(RootFolderStore.Folders));

        Assert.False(RootFolderStore.Add(folder.ToUpperInvariant()));
        Assert.Single(RootFolderStore.Folders);
    }

    [Fact]
    public void Remove_drops_folder_and_leaves_others()
    {
        string first = Folder("A");
        string second = Folder("B");
        RootFolderStore.Add(first);
        RootFolderStore.Add(second);

        Assert.True(RootFolderStore.Remove(first));
        Assert.Equal(Path.GetFullPath(second), Assert.Single(RootFolderStore.Folders));
        Assert.False(RootFolderStore.Remove(first));
    }

    [Fact]
    public void Changes_persist_to_local_settings_json()
    {
        string first = Folder("A");
        string second = Folder("B");

        RootFolderStore.Add(first);
        RootFolderStore.Remove(first);
        RootFolderStore.Add(second);

        AppState.ROOT_FOLDERS = null;
        LocalSettingsStore.ResetCache();
        Assert.Equal(Path.GetFullPath(second), Assert.Single(RootFolderStore.Folders));

        RootFolderStore.Remove(second);
        AppState.ROOT_FOLDERS = null;
        LocalSettingsStore.ResetCache();
        Assert.Empty(RootFolderStore.Folders);
    }

    [Fact]
    public void Changes_replace_the_list_instead_of_mutating_it()
    {
        IReadOnlyList<string> before = RootFolderStore.Folders;

        RootFolderStore.Add(Folder("A"));

        Assert.Empty(before);
        Assert.Single(RootFolderStore.Folders);
    }

    [Fact]
    public void EnsureLoaded_imports_legacy_env_var_once_into_local_settings()
    {
        Environment.SetEnvironmentVariable(AppPaths.RootFoldersEnvVar, @"D:\Clips; E:\Replays ;");
        AppState.ROOT_FOLDERS = null;

        RootFolderStore.EnsureLoaded();

        Assert.Equal(new[] { @"D:\Clips", @"E:\Replays" }, RootFolderStore.Folders);

        Environment.SetEnvironmentVariable(AppPaths.RootFoldersEnvVar, null);
        AppState.ROOT_FOLDERS = null;
        LocalSettingsStore.ResetCache();
        Assert.Equal(new[] { @"D:\Clips", @"E:\Replays" }, RootFolderStore.Folders);
    }

    private string Folder(string name)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }
}
