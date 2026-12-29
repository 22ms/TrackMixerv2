using TrackMixerv2;
using TrackMixerv2.ScenarioTests.Support;

namespace TrackMixerv2.ScenarioTests.Scenarios;

[Collection(AppStateCollection.Name)]
public sealed class PlaylistNavigationScenarioTests : IDisposable
{
    private readonly ClipLibrary _library = new(nameof(PlaylistNavigationScenarioTests));

    public PlaylistNavigationScenarioTests()
    {
        AppState.Reset();
        _library.InstallAsRootFolder();
    }

    [Fact]
    public void FindExistingPathForward_skips_missing_files()
    {
        var baseTime = DateTime.Now.AddDays(-2);
        string first = _library.AddClip("first.mp4", baseTime);
        string second = _library.AddClip("second.mp4", baseTime.AddMinutes(1));
        string third = _library.AddClip("third.mp4", baseTime.AddMinutes(2));
        File.Delete(second);

        PlaylistIndex index = PlaylistIndexCache.GetChrono(_library.RootPath);
        Assert.True(index.TryGetIndex(first, out int firstIndex));

        Assert.Equal(third, PlaylistNavigation.FindExistingPathForward(index, firstIndex + 1));
    }

    [Fact]
    public void GetNeighbors_knows_the_ends_and_finds_clips_added_later()
    {
        var baseTime = DateTime.Now.AddDays(-2);
        string first = _library.AddClip("first.mp4", baseTime);
        string last = _library.AddClip("last.mp4", baseTime.AddMinutes(1));
        var config = new PlaylistHelper.PlaylistConfig(PlaylistHelper.PlaylistMode.Chrono, TimeSpan.FromDays(30), subfolderOnly: false);

        Assert.Equal((false, true), PlaylistHelper.GetNeighbors(config, first));
        Assert.Equal((true, false), PlaylistHelper.GetNeighbors(config, last));

        _library.AddClip("new.mp4", baseTime.AddMinutes(2));
        Assert.Equal((true, true), PlaylistHelper.GetNeighbors(config, last));
    }

    [Fact]
    public void GetNeighbors_leads_from_an_unrated_clip_to_the_best_rated_one()
    {
        string unrated = _library.AddClip("unrated.mp4", DateTime.Now.AddDays(-2));
        string rated = _library.AddClip("rated.mp4", DateTime.Now.AddDays(-1));
        TrackMetadataStore.UpdateEntry(AppState.TRACK_METADATA, rated, 50, []);
        var config = new PlaylistHelper.PlaylistConfig(PlaylistHelper.PlaylistMode.Rating, TimeSpan.FromDays(30), subfolderOnly: false);

        Assert.Equal((false, true), PlaylistHelper.GetNeighbors(config, unrated));
        Assert.Equal((false, false), PlaylistHelper.GetNeighbors(config, rated));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetNeighbors_without_a_root_folder_stay_available_to_ask_for_one(bool promptSuppressed)
    {
        string clip = _library.AddClip("clip.mp4", DateTime.Now.AddDays(-1));
        AppState.ROOT_FOLDERS = [];
        AppState.RootFolderPromptSuppressed = promptSuppressed;

        Assert.Equal((!promptSuppressed, !promptSuppressed), PlaylistHelper.GetNeighbors(new(), clip));
    }

    [Fact]
    public async Task GetTrack_rebuilds_chrono_when_at_last_cached_clip_and_new_file_appears()
    {
        var baseTime = DateTime.Now.AddDays(-2);
        string first = _library.AddClip("first.mp4", baseTime);
        string second = _library.AddClip("second.mp4", baseTime.AddMinutes(1));

        var config = new PlaylistHelper.PlaylistConfig(PlaylistHelper.PlaylistMode.Chrono, TimeSpan.FromDays(30), subfolderOnly: false);
        string? beforeNewClip = await PlaylistHelper.GetTrack(config, second, PlaylistHelper.Direction.Next);
        Assert.Null(beforeNewClip);

        string third = _library.AddClip("third.mp4", baseTime.AddMinutes(2));
        string? afterNewClip = await PlaylistHelper.GetTrack(config, second, PlaylistHelper.Direction.Next);

        Assert.Equal(third, afterNewClip);
        Assert.NotEqual(first, afterNewClip);
    }

    [Fact]
    public async Task GetTrack_falls_back_to_previous_when_deleting_latest_chrono_clip()
    {
        var baseTime = DateTime.Now.AddDays(-2);
        string first = _library.AddClip("first.mp4", baseTime);
        string latest = _library.AddClip("latest.mp4", baseTime.AddMinutes(5));

        var config = new PlaylistHelper.PlaylistConfig(PlaylistHelper.PlaylistMode.Chrono, TimeSpan.FromDays(30), subfolderOnly: false);

        Assert.Null(await PlaylistHelper.GetTrack(config, latest, PlaylistHelper.Direction.Next));
        Assert.Equal(first, await PlaylistHelper.GetTrack(config, latest, PlaylistHelper.Direction.Previous));
    }

    [Theory]
    [InlineData(0, "0,1,2,3,4")]
    [InlineData(3, "2,3,4,5,6")]
    [InlineData(6, "3,4,5,6,7")]
    [InlineData(7, "3,4,5,6,7")]
    public void Nearby_tracks_show_the_clips_around_the_current_one(int current, string expected)
    {
        string[] clips = AddClips(8);

        Assert.Equal(expected, NearbyNames(clips[current]));
    }

    [Fact]
    public void Nearby_tracks_skip_missing_files()
    {
        string[] clips = AddClips(8);
        PlaylistIndexCache.GetChrono(_library.RootPath);
        File.Delete(clips[2]);
        File.Delete(clips[4]);

        Assert.Equal("1,3,5,6,7", NearbyNames(clips[3]));
    }

    [Fact]
    public void Nearby_tracks_of_a_clip_outside_the_playlist_start_at_the_first_clip()
    {
        AddClips(8);

        Assert.Equal("0,1,2,3,4", NearbyNames(@"C:\not-in-any-root\clip.mp4"));
    }

    [Fact]
    public void Nearby_tracks_are_empty_without_root_folders()
    {
        string[] clips = AddClips(2);
        AppState.ROOT_FOLDERS = [];

        Assert.Equal("", NearbyNames(clips[0]));
    }

    private string[] AddClips(int count)
    {
        var baseTime = DateTime.Now.AddDays(-2);
        return Enumerable.Range(0, count)
            .Select(i => _library.AddClip($"{i}.mp4", baseTime.AddMinutes(i)))
            .ToArray();
    }

    private static string NearbyNames(string currentFile)
    {
        var config = new PlaylistHelper.PlaylistConfig(PlaylistHelper.PlaylistMode.Chrono, TimeSpan.FromDays(30), subfolderOnly: false);
        return string.Join(",", PlaylistHelper.GetNearbyTracks(config, currentFile, 5).Select(Path.GetFileNameWithoutExtension));
    }

    public void Dispose()
    {
        _library.Dispose();
        AppState.Reset();
    }
}
