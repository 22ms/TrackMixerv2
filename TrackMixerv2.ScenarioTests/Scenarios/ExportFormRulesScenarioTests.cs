using TrackMixerv2;
using TrackMixerv2.ScenarioTests.Support;

namespace TrackMixerv2.ScenarioTests.Scenarios;

public sealed class ExportFormRulesScenarioTests : IDisposable
{
    private readonly ClipLibrary _library = new();

    [Theory]
    [InlineData("", "", true)]
    [InlineData("4.2", "", true)]
    [InlineData("00:04", "00:16", true)]
    [InlineData("8", "4", false)]
    [InlineData("4", "4", false)]
    [InlineData("4", "17", false)]
    [InlineData("16", "", false)]
    [InlineData("soon", "", false)]
    [InlineData("99999999999999", "", false)]
    public void Trim_is_checked_against_the_clip(string start, string end, bool valid)
    {
        Assert.Equal(valid, ExportFormRules.ReadTrim(start, end, TimeSpan.FromSeconds(16)).Error == null);
    }

    [Fact]
    public void Trim_of_a_clip_with_unknown_length_only_needs_the_right_order()
    {
        Assert.Null(ExportFormRules.ReadTrim("10", "99", TimeSpan.Zero).Error);
    }

    [Theory]
    [InlineData(4.219, "00:04.21")]
    [InlineData(3725.5, "01:02:05.50")]
    public void The_current_position_can_be_read_back(double seconds, string expected)
    {
        string text = ExportFormRules.FormatTime(TimeSpan.FromSeconds(seconds));

        Assert.Equal(expected, text);
        Assert.InRange(seconds - ExportPipeline.ParseTimeInput(text).TotalSeconds, 0, 0.01);
    }

    [Fact]
    public void A_size_too_small_for_the_length_is_rejected()
    {
        Assert.Null(ExportFormRules.GetSizeError(10, 60));
        Assert.NotNull(ExportFormRules.GetSizeError(10, 3600));
    }

    [Fact]
    public void The_default_name_skips_taken_ones()
    {
        string[] taken = [@"C:\out\a_MIXED.mkv", @"C:\out\a_MIXED (2).mkv"];

        Assert.Equal(@"C:\out\a_MIXED (3).mkv", ExportFormRules.GetDefaultOutputPath(@"C:\out", @"D:\clips\a.mkv", taken.Contains));
    }

    [Theory]
    [InlineData(@"C:\out\a.mp4", @"C:\out\a.mp4")]
    [InlineData(@"C:\out\a.MP4", @"C:\out\a.MP4")]
    [InlineData(@"C:\out\a", @"C:\out\a.mkv")]
    [InlineData(@"C:\out\a.webm", @"C:\out\a.webm.mkv")]
    [InlineData(@"""C:\out\my.clip.mov""", @"C:\out\my.clip.mov")]
    public void The_name_gets_an_extension_that_can_hold_the_export(string typed, string expected)
    {
        Assert.Equal(expected, ExportFormRules.CompleteOutputPath(typed, @"D:\clips\a.mkv"));
    }

    [Fact]
    public void Dragged_handles_stay_inside_the_clip_and_never_cross()
    {
        TimeSpan start = TimeSpan.FromSeconds(4), end = TimeSpan.FromSeconds(10), duration = TimeSpan.FromSeconds(20);

        Assert.Equal(TimeSpan.Zero, ExportFormRules.LimitStart(TimeSpan.FromSeconds(-3), end));
        Assert.Equal(start, ExportFormRules.LimitStart(start, end));
        Assert.True(ExportFormRules.LimitStart(TimeSpan.FromSeconds(15), end) < end);

        Assert.Equal(duration, ExportFormRules.LimitEnd(TimeSpan.FromSeconds(25), start, duration));
        Assert.Equal(end, ExportFormRules.LimitEnd(end, start, duration));
        Assert.True(ExportFormRules.LimitEnd(TimeSpan.Zero, start, duration) > start);
    }

    [Fact]
    public void Only_safe_targets_are_accepted()
    {
        string clip = _library.AddClip("clip.mp4", DateTime.Now);
        string existing = _library.AddClip("existing.mp4", DateTime.Now);
        string free = Path.Combine(_library.RootPath, "new.mp4");

        Assert.Null(PathError(free));
        Assert.NotNull(PathError(""));
        Assert.NotNull(PathError("new.mp4"));
        Assert.NotNull(PathError(Path.Combine(_library.RootPath, "missing", "new.mp4")));
        Assert.NotNull(PathError(existing));
        Assert.Null(PathError(existing, replaceConfirmed: existing));
        Assert.NotNull(PathError(clip, replaceConfirmed: clip));
        Assert.NotNull(ExportFormRules.GetPathError(free, clip, null, queued => queued == free));

        string? PathError(string path, string? replaceConfirmed = null) =>
            ExportFormRules.GetPathError(path, clip, replaceConfirmed, _ => false);
    }

    public void Dispose() => _library.Dispose();
}
