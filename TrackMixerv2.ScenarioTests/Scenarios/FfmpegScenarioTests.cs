namespace TrackMixerv2.ScenarioTests.Scenarios;

public sealed class FfmpegScenarioTests
{
    private const string Output = """
        Input #0, matroska,webm, from 'Stream #0:9: Audio: trap.mkv':
          Metadata:
            title           : Stream #0:8: Audio: trap
          Duration: 01:02:03.45, start: 0.000000, bitrate: 1200 kb/s
          Stream #0:0: Video: h264 (High), yuv420p, 1920x1080, 60 fps
          Stream #0:1(ger): Audio: aac (LC), 48000 Hz, stereo, fltp
          Stream #0:2[0x3](und): Audio: pcm_s16le, 48000 Hz, stereo, s16
          Stream #0:3: Subtitle: subrip
        """;

    [Fact]
    public void Clip_length_and_audio_tracks_come_from_ffmpeg_output()
    {
        ClipInfo clip = Ffmpeg.ParseClipInfo(Output);

        Assert.Equal(3723.45, clip.DurationSeconds, 2);
        Assert.Equal(2, clip.AudioStreamCount);
    }

    [Fact]
    public void Unknown_length_reads_as_zero() =>
        Assert.Equal(new ClipInfo(0, 0), Ffmpeg.ParseClipInfo("  Duration: N/A, bitrate: N/A"));

    [Fact]
    public void Export_arguments_trim_the_mixed_output()
    {
        string[] arguments = ExportPipeline.BuildArguments(
            "in \"a\".mkv", "out.mkv", "[0:a:0]volume=1[mixedaudio]", ["-c:v", "libx264"], TimeSpan.FromSeconds(1.5), null);

        Assert.Equal(
            ["-hide_banner", "-nostdin", "-y", "-i", "in \"a\".mkv", "-filter_complex", "[0:a:0]volume=1[mixedaudio]",
                "-map", "[mixedaudio]", "-map", "0:v", "-c:v", "libx264", "-ss", "00:00:01.5000000", "out.mkv"],
            arguments);
    }
}
