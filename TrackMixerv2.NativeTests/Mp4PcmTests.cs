using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace TrackMixerv2.NativeTests;

public sealed class Mp4PcmTests
{
    private static readonly Guid FpcmSubtype = new("6670636D-767A-494D-B478-F29D25DC9037");
    private static readonly Guid IpcmSubtype = new("6970636D-767A-494D-B478-F29D25DC9037");

    [Theory]
    [InlineData(true, true, 32)]
    [InlineData(true, false, 32)]
    [InlineData(true, true, 64)]
    [InlineData(false, true, 16)]
    [InlineData(false, false, 24)]
    [InlineData(false, true, 32)]
    public void TryDetect_reads_pcmC_box_from_stsd(bool isFloat, bool littleEndian, int bits)
    {
        byte[] stsd = BuildStsd(isFloat ? "fpcm"u8 : "ipcm"u8, littleEndian, (byte)bits);
        Assert.True(Mp4PcmFormat.TryDetect(isFloat ? FpcmSubtype : IpcmSubtype, stsd, 16, out Mp4PcmFormat format));
        Assert.Equal(isFloat, format.IsFloat);
        Assert.Equal(littleEndian, format.IsLittleEndian);
        Assert.Equal(bits, format.BitsPerSample);
    }

    [Fact]
    public void ConvertToFloat32_handles_fpcm_and_ipcm_endianness_and_bit_depths()
    {
        // fpcm 32-bit LE and BE
        byte[] f32Le = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(f32Le, -0.75f);
        Assert.Equal(-0.75f, ConvertSingle(new Mp4PcmFormat(true, true, 32), f32Le), precision: 5);

        byte[] f32Be = new byte[4];
        BinaryPrimitives.WriteSingleBigEndian(f32Be, 0.25f);
        Assert.Equal(0.25f, ConvertSingle(new Mp4PcmFormat(true, false, 32), f32Be), precision: 5);

        // ipcm 16-bit LE
        byte[] i16Le = new byte[2];
        BinaryPrimitives.WriteInt16LittleEndian(i16Le, -16384);
        Assert.Equal(-0.5f, ConvertSingle(new Mp4PcmFormat(false, true, 16), i16Le), precision: 5);

        // ipcm 24-bit LE and BE (-4194304 = -0.5)
        byte[] i24Le = [0x00, 0x00, 0xC0];
        Assert.Equal(-0.5f, ConvertSingle(new Mp4PcmFormat(false, true, 24), i24Le), precision: 5);

        byte[] i24Be = [0x40, 0x00, 0x00];
        Assert.Equal(0.5f, ConvertSingle(new Mp4PcmFormat(false, false, 24), i24Be), precision: 5);

        // ipcm 32-bit LE
        byte[] i32Le = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(i32Le, 1073741824);
        Assert.Equal(0.5f, ConvertSingle(new Mp4PcmFormat(false, true, 32), i32Le), precision: 5);
    }

    [Theory]
    [InlineData("pcm_f32le")]
    [InlineData("pcm_s16le")]
    [InlineData("pcm_s24le")]
    public async Task AudioTrackReader_decodes_and_seeks_pcm_in_mp4(string ffmpegCodec)
    {
        string path = GeneratePcmMp4(ffmpegCodec, durationSeconds: 3);
        try
        {
            uint[] streamIds = await GetAudioStreamIdsAsync(path);
            Assert.Equal(2, streamIds.Length);

            double[] expectedFreqs = [330, 660];
            for (int track = 0; track < 2; track++)
            {
                using var reader = new AudioTrackReader(path, streamIds[track]);
                Assert.Equal(48000u, reader.SampleRate);
                Assert.Equal(2u, reader.Channels);
                Assert.InRange(reader.Duration.TotalSeconds, 2.5, 3.5);

                reader.Seek(TimeSpan.FromSeconds(1.25));
                Assert.True(reader.TryRead(out byte[] firstPcm, out TimeSpan firstTs, out TimeSpan firstDur));
                Assert.InRange(firstTs.TotalSeconds, 1.24, 1.26);
                Assert.Equal(firstPcm.Length / 8, (int)Math.Round(firstDur.TotalSeconds * reader.SampleRate));

                var samples = new List<float>(MemoryMarshal.Cast<byte, float>(firstPcm).ToArray());
                int wanted = (int)(0.5 * reader.SampleRate * reader.Channels);
                while (samples.Count < wanted && reader.TryRead(out byte[] pcm, out _, out _))
                    samples.AddRange(MemoryMarshal.Cast<byte, float>(pcm).ToArray());

                Assert.InRange(
                    Fixtures.EstimateFrequency(samples, 2, reader.SampleRate),
                    expectedFreqs[track] * 0.97,
                    expectedFreqs[track] * 1.03);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AudioTrackSource_plays_fpcm_mp4_tracks_on_timeline()
    {
        string path = GeneratePcmMp4("pcm_f32le", durationSeconds: 3);
        var players = new List<MediaPlayer>();
        var sources = new List<AudioTrackSource>();
        try
        {
            uint[] streamIds = await GetAudioStreamIdsAsync(path);
            foreach (uint streamId in streamIds)
            {
                var source = new AudioTrackSource(path, streamId);
                var player = new MediaPlayer { AutoPlay = false, IsMuted = true, Volume = 0 };
                player.CommandManager.IsEnabled = false;
                sources.Add(source);
                players.Add(player);
                await OpenAsync(player, MediaSource.CreateFromMediaStreamSource(source.MediaStreamSource));
            }

            var timeline = new MediaTimelineController { ClockRate = 1.0 };
            foreach (var player in players)
                player.TimelineController = timeline;

            timeline.Start();
            await Task.Delay(1200);
            TimeSpan reference = players[0].PlaybackSession.Position;
            foreach (var player in players)
            {
                Assert.Equal(MediaPlaybackState.Playing, player.PlaybackSession.PlaybackState);
                Assert.InRange(Math.Abs((player.PlaybackSession.Position - reference).TotalMilliseconds), 0, 40);
            }
            Assert.InRange(timeline.Position.TotalSeconds, 0.2, 2.5);
        }
        finally
        {
            foreach (var player in players)
                player.Dispose();
            foreach (var source in sources)
                source.Dispose();
            File.Delete(path);
        }
    }

    private static float ConvertSingle(Mp4PcmFormat format, byte[] raw)
    {
        byte[] dst = new byte[4];
        Assert.Equal(4, format.ConvertToFloat32(raw, dst));
        return MemoryMarshal.Cast<byte, float>(dst)[0];
    }

    private static byte[] BuildStsd(ReadOnlySpan<byte> fourcc, bool littleEndian, byte bits)
    {
        // 16B stsd header + 36B AudioSampleEntry v0 + 14B pcmC box = 66B
        byte[] buf = new byte[66];
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0, 4), (uint)buf.Length);
        "stsd"u8.CopyTo(buf.AsSpan(4, 4));
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(12, 4), 1);

        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(16, 4), 50);
        fourcc.CopyTo(buf.AsSpan(20, 4));

        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(52, 4), 14);
        "pcmC"u8.CopyTo(buf.AsSpan(56, 4));
        buf[64] = (byte)(littleEndian ? 1 : 0);
        buf[65] = bits;
        return buf;
    }

    private static string GeneratePcmMp4(string audioCodec, int durationSeconds)
    {
        string path = Path.Combine(Path.GetTempPath(), $"tm-pcm-{audioCodec}-{Guid.NewGuid():N}.mp4");
        var psi = new ProcessStartInfo("ffmpeg",
            $"-v error -y -f lavfi -i testsrc=s=160x120:r=30:d={durationSeconds} " +
            $"-f lavfi -i sine=frequency=330:sample_rate=48000:duration={durationSeconds} " +
            $"-f lavfi -i sine=frequency=660:sample_rate=48000:duration={durationSeconds} " +
            $"-map 0:v:0 -map 1:a:0 -map 2:a:0 -c:v libx264 -preset ultrafast -pix_fmt yuv420p " +
            $"-c:a {audioCodec} -ac 2 -movflags +faststart \"{path}\"")
        {
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg exited with {proc.ExitCode}: {stderr}");
        return path;
    }

    private static async Task<uint[]> GetAudioStreamIdsAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var player = new MediaPlayer { AutoPlay = false, IsMuted = true, Volume = 0 };
        var item = new MediaPlaybackItem(MediaSource.CreateFromStorageFile(file));
        await OpenAsync(player, item);
        return item.AudioTracks.Select(track => uint.Parse(track.Id)).ToArray();
    }

    private static async Task OpenAsync(MediaPlayer player, IMediaPlaybackSource source)
    {
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.MediaOpened += (_, _) => opened.TrySetResult();
        player.MediaFailed += (_, args) => opened.TrySetException(new InvalidOperationException(args.ErrorMessage));
        player.Source = source;
        await opened.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
