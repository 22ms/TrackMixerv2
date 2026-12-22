using TrackMixerv2;

namespace TrackMixerv2.ScenarioTests.Scenarios;

public sealed class PlaybackProblemScenarioTests
{
    private const string FlacInMp4 = "{664C6143-767A-494D-B478-F29D25DC9037}";
    private const string Dts = "{A2E58EB7-0FA9-48BB-A40C-FA0E156D0645}";
    private static readonly TrackCodec H264 = new("H264", true);

    private static PlaybackProblem? Diagnose(TrackCodec? video, TrackCodec[] audio, string? failure = null) =>
        PlaybackProblem.Diagnose(video, audio, failure, ".mp4", "2.7.1.0");

    [Fact]
    public void Playable_clip_has_no_problem() =>
        Assert.Null(Diagnose(H264, [new("AAC", true, "Mic")]));

    [Theory]
    [InlineData("AV1", "AV1 video can't be played", "9MVZQVXJBQ9V")]
    [InlineData("{61763031-767A-494D-B478-F29D25DC9037}", "AV1 video can't be played", "9MVZQVXJBQ9V")]
    [InlineData("HEVC", "HEVC video can't be played", "9NMZLZ57R3T7")]
    [InlineData("VP9", "VP9 video can't be played", "9N4D0MSMP0PT")]
    public void Missing_video_extension_links_to_its_store_page(string subtype, string title, string productId)
    {
        // The failure that follows a missing extension must not replace the Store button.
        foreach (string? failure in new[] { null, "DecodingError 0x80004005" })
        {
            PlaybackProblem problem = Diagnose(new(subtype, false), [], failure)!;
            Assert.Equal(title, problem.Title);
            Assert.Equal(productId, problem.StoreProductId);
            Assert.Null(problem.Details);
        }
    }

    [Fact]
    public void Only_hevc_is_announced_as_paid()
    {
        Assert.Contains("paid", Diagnose(new("HEVC", false), [])!.Message);
        Assert.DoesNotContain("paid", Diagnose(new("AV1", false), [])!.Message);
    }

    [Fact]
    public void Undecodable_audio_names_the_track_and_format()
    {
        PlaybackProblem problem = Diagnose(H264,
            [new("AAC", true, "Mic"), new(FlacInMp4, false, "Discord"), new(Dts, false, "Track 3")])!;

        Assert.Equal("Some audio tracks can't be played", problem.Title);
        Assert.Equal(
            $"Track 2 (Discord) uses an unsupported format: fLaC.{Environment.NewLine}Track 3 uses an unsupported format.",
            problem.Message);
        Assert.Null(problem.StoreProductId);
        Assert.Null(problem.Details);
    }

    [Fact]
    public void Missing_vorbis_decoder_links_to_web_media_extensions() =>
        Assert.Equal("9N5TDP8VCMHS", Diagnose(H264, [new("Vorbis", false, "Mic")])!.StoreProductId);

    [Fact]
    public void Failure_with_a_working_decoder_offers_details_instead_of_the_store()
    {
        PlaybackProblem problem = Diagnose(new("AV1", true), [new("AAC", true, "Mic"), new("Unknown", false, "Game")], "DecodingError 0x80004005")!;

        Assert.Equal("This clip couldn't be played", problem.Title);
        Assert.Equal("AV1 video, DecodingError 0x80004005", problem.Message);
        Assert.Null(problem.StoreProductId);
        Assert.Equal(
            string.Join(Environment.NewLine,
                "TrackMixer 2.7.1.0", "File type: .mp4", "Video: AV1", "Audio tracks: 2 (AAC, Unknown)", "Error: DecodingError 0x80004005"),
            problem.Details);
    }

    [Fact]
    public void Unreadable_file_and_unknown_video_codec_offer_details()
    {
        Assert.Equal("Unknown format, SourceNotSupported 0xC00D36C4", Diagnose(null, [], "SourceNotSupported 0xC00D36C4")!.Message);
        Assert.Equal("Unknown video, no decoder", Diagnose(new("Unknown", false), [])!.Message);
    }
}
