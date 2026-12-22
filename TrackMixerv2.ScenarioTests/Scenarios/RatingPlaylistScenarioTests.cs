using TrackMixerv2;
using TrackMixerv2.ScenarioTests.Support;
using static TrackMixerv2.PlaylistHelper;

namespace TrackMixerv2.ScenarioTests.Scenarios;

[Collection(AppStateCollection.Name)]
public sealed class RatingPlaylistScenarioTests : IDisposable
{
    private readonly ClipLibrary _library = new(nameof(RatingPlaylistScenarioTests));
    private readonly PlaylistConfig _config = new(PlaylistMode.Rating, TimeSpan.FromDays(30), subfolderOnly: false);

    public RatingPlaylistScenarioTests()
    {
        AppState.Reset();
        _library.InstallAsRootFolder();
        _config.TimeSpan = TimeSpan.FromDays(30);
    }

    [Fact]
    public async Task Rating_playlist_advances_by_score_not_capture_time()
    {
        var now = DateTime.Now.AddHours(-1);
        string low = _library.AddClip("low.mp4", now);
        string mid = _library.AddClip("mid.mp4", now.AddMinutes(1));
        string high = _library.AddClip("high.mp4", now.AddMinutes(2));

        AppState.TRACK_METADATA[low] = new TrackMetadata(2, new List<double> { 100 });
        AppState.TRACK_METADATA[mid] = new TrackMetadata(5, new List<double> { 100 });
        AppState.TRACK_METADATA[high] = new TrackMetadata(9, new List<double> { 100 });

        Assert.Equal(mid, await GetTrack(_config, high, Direction.Next));
        Assert.Equal(low, await GetTrack(_config, mid, Direction.Next));
        Assert.Equal(mid, await GetTrack(_config, low, Direction.Previous));
    }

    [Fact]
    public void Unrated_clip_is_redirected_to_top_rated_clip_in_window()
    {
        var now = DateTime.Now.AddHours(-2);
        string unrated = _library.AddClip("new-clip.mp4", now);
        string ratedLow = _library.AddClip("rated-low.mp4", now.AddMinutes(-5));
        string ratedHigh = _library.AddClip("rated-high.mp4", now.AddMinutes(-10));

        AppState.TRACK_METADATA[ratedLow] = new TrackMetadata(3, new List<double> { 80 });
        AppState.TRACK_METADATA[ratedHigh] = new TrackMetadata(8, new List<double> { 60 });

        Assert.Equal(ratedHigh, IsInRatings(_config, unrated));
    }

    [Fact]
    public void Rated_clip_stays_put_when_already_in_rating_playlist()
    {
        var now = DateTime.Now.AddHours(-1);
        string clip = _library.AddClip("rated.mp4", now);
        string other = _library.AddClip("other.mp4", now.AddMinutes(-3));

        AppState.TRACK_METADATA[clip] = new TrackMetadata(7, new List<double> { 100 });
        AppState.TRACK_METADATA[other] = new TrackMetadata(9, new List<double> { 100 });

        Assert.Null(IsInRatings(_config, clip));
    }

    [Fact]
    public async Task Rating_and_chrono_playlists_span_all_configured_root_folders()
    {
        using var second = new ClipLibrary(nameof(RatingPlaylistScenarioTests) + "_Second");
        AppState.ROOT_FOLDERS = new List<string> { _library.RootPath, second.RootPath };

        var baseTime = DateTime.Now.AddHours(-2);
        string firstClip = _library.AddClip("root1-clip.mp4", baseTime);
        string secondClip = second.AddClip("root2-clip.mp4", baseTime.AddMinutes(10));

        AppState.TRACK_METADATA[firstClip] = new TrackMetadata(5, new List<double> { 100 });
        AppState.TRACK_METADATA[secondClip] = new TrackMetadata(9, new List<double> { 100 });

        Assert.Equal(firstClip, await GetTrack(_config, secondClip, Direction.Next));
        Assert.Equal(secondClip, await GetTrack(new PlaylistConfig(PlaylistMode.Chrono, TimeSpan.FromDays(30), false), firstClip, Direction.Next));
    }

    [Fact]
    public async Task Zero_rated_entries_are_excluded_from_rating_playlist()
    {
        var now = DateTime.Now.AddHours(-1);
        string rated = _library.AddClip("rated.mp4", now);
        string zeroRated = _library.AddClip("sliders-only.mp4", now.AddMinutes(1));

        AppState.TRACK_METADATA[rated] = new TrackMetadata(6, new List<double> { 100 });
        AppState.TRACK_METADATA[zeroRated] = new TrackMetadata(0, new List<double> { 50 });

        Assert.Null(await GetTrack(_config, rated, Direction.Next));
        Assert.Equal(rated, IsInRatings(_config, zeroRated));
    }

    [Fact]
    public void Copied_clip_uses_earlier_last_write_time_for_window_and_order()
    {
        string oldClip = _library.AddClip("copied-old.mp4", DateTime.Now.AddHours(-1));
        File.SetLastWriteTime(oldClip, DateTime.Now.AddDays(-120));
        FileTimeCache.Remove(oldClip);

        AppState.TRACK_METADATA[oldClip] = new TrackMetadata(8, new List<double> { 100 });

        PlaylistIndex last30Days = PlaylistIndexCache.GetRating(AppState.ROOT_FOLDERS!, TimeSpan.FromDays(30));
        PlaylistIndex lastYear = PlaylistIndexCache.GetRating(AppState.ROOT_FOLDERS!, TimeSpan.FromDays(365));

        Assert.Empty(last30Days.OrderedPaths);
        Assert.Equal(oldClip, Assert.Single(lastYear.OrderedPaths));
    }

    [Fact]
    public void Moved_or_transcoded_clip_relinks_stale_rating_by_filename_stem()
    {
        var now = DateTime.Now.AddHours(-1);
        string newMkv = _library.AddClip("converted\\Replay 2024-01-01.mkv", now);
        string oldMissingMp4 = Path.Combine(_library.RootPath, "old", "Replay 2024-01-01.mp4");

        AppState.TRACK_METADATA[oldMissingMp4] = new TrackMetadata(88, new List<double> { 70, 90 });

        Assert.True(TrackMetadataStore.TryGetOrRelink(AppState.TRACK_METADATA, newMkv, out TrackMetadata? relinked, out bool didRelink));
        Assert.True(didRelink);
        Assert.Equal(88, relinked!.Rating);
        Assert.True(AppState.TRACK_METADATA.ContainsKey(newMkv));
        Assert.False(AppState.TRACK_METADATA.ContainsKey(oldMissingMp4));
    }

    [Fact]
    public void Rating_stays_with_the_original_while_its_drive_is_disconnected()
    {
        char unusedDrive = Enumerable.Range('D', 'Z' - 'D' + 1)
            .Select(letter => (char)letter)
            .First(letter => !Directory.Exists($@"{letter}:\"));
        string original = $@"{unusedDrive}:\Clips\Replay 2024-01-01.mp4";
        string copy = _library.AddClip("Replay 2024-01-01.mp4", DateTime.Now.AddHours(-1));
        AppState.TRACK_METADATA[original] = new TrackMetadata(88, new List<double> { 70, 90 });

        Assert.False(TrackMetadataStore.TryGetOrRelink(AppState.TRACK_METADATA, copy, out _, out bool relinked));
        Assert.False(relinked);
        Assert.Empty(PlaylistIndexCache.GetRating(AppState.ROOT_FOLDERS!, TimeSpan.FromDays(30)).OrderedPaths);
        Assert.Equal(88, AppState.TRACK_METADATA[original].Rating);
        Assert.False(AppState.TRACK_METADATA.ContainsKey(copy));
    }

    [Fact]
    public void Rating_playlist_relinks_a_clip_moved_on_a_connected_drive()
    {
        string moved = _library.AddClip("new\\Replay 2024-01-02.mkv", DateTime.Now.AddHours(-1));
        string old = Path.Combine(_library.RootPath, "old", "Replay 2024-01-02.mp4");
        AppState.TRACK_METADATA[old] = new TrackMetadata(64, new List<double> { 100 });

        Assert.Equal(moved, Assert.Single(PlaylistIndexCache.GetRating(AppState.ROOT_FOLDERS!, TimeSpan.FromDays(30)).OrderedPaths));
        Assert.False(AppState.TRACK_METADATA.ContainsKey(old));
    }

    public void Dispose()
    {
        _library.Dispose();
        AppState.Reset();
    }
}
