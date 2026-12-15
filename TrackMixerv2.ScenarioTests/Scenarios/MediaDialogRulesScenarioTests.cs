using TrackMixerv2;

namespace TrackMixerv2.ScenarioTests.Scenarios;

public sealed class MediaDialogRulesScenarioTests
{
    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 2, false)]
    public void ShouldShowForOpenGeneration_skips_stale_media(
        int requestedGeneration,
        int currentGeneration,
        bool expected)
    {
        Assert.Equal(expected, MediaDialogRules.ShouldShowForOpenGeneration(requestedGeneration, currentGeneration));
    }

    [Theory]
    [InlineData("C:\\clip.mp4", true, true)]
    [InlineData("C:\\clip.mp4", false, false)]
    [InlineData(null, true, false)]
    public void ShouldShowCodecFailureDialog_requires_existing_media_path(
        string? mediaPath,
        bool mediaFileExists,
        bool expected)
    {
        Assert.Equal(expected, MediaDialogRules.ShouldShowCodecFailureDialog(mediaPath, mediaFileExists));
    }

    [Theory]
    [InlineData(0, true, false)]
    [InlineData(0, false, false)]
    [InlineData(1, true, true)]
    [InlineData(1, false, false)]
    [InlineData(5, false, false)]
    public void ShouldFallbackToContainerPlayer_skips_primary_and_unsupported_tracks(
        int trackIndex,
        bool decoderSupported,
        bool expected)
    {
        Assert.Equal(expected, MediaDialogRules.ShouldFallbackToContainerPlayer(trackIndex, decoderSupported));
    }

    [Fact]
    public void HasUnsupportedTrack_stays_quiet_when_reader_decoded_system_unsupported_audio()
    {
        Assert.False(MediaDialogRules.HasUnsupportedTrack(
            videoSupported: true,
            audioDecodedDirectly: [true, true],
            audioDecoderSupported: [false, false]));
    }

    [Fact]
    public void HasUnsupportedTrack_warns_when_video_or_unhandled_audio_is_unsupported()
    {
        Assert.True(MediaDialogRules.HasUnsupportedTrack(
            videoSupported: false,
            audioDecodedDirectly: [true],
            audioDecoderSupported: [true]));

        Assert.True(MediaDialogRules.HasUnsupportedTrack(
            videoSupported: true,
            audioDecodedDirectly: [true, false],
            audioDecoderSupported: [false, false]));
    }
}
