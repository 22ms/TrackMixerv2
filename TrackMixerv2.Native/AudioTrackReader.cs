using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;

namespace TrackMixerv2;

/// <summary>
/// Decodes one audio stream of a media file to 32-bit float PCM with Media Foundation and
/// never touches the video stream, so seeking only demuxes instead of decoding video.
/// The stream index is Media Foundation's, which is what WinRT exposes as AudioTrack.Id.
/// It is not the container order: the MP4 source lists audio streams in reverse.
/// </summary>
public sealed class AudioTrackReader : IDisposable
{
    private const uint AllStreams = 0xFFFFFFFE;
    private const uint MediaSourceStream = 0xFFFFFFFF;
    private const int MF_E_INVALIDSTREAMNUMBER = unchecked((int)0xC00D36B3);
    private const int RawPcmBatchFrames = 1024;
    private static readonly Lazy<bool> MediaFoundationStarted = new(() =>
    {
        PInvoke.MFStartup(PInvoke.MF_VERSION, 0).ThrowOnFailure();
        return true;
    });

    private readonly object _lock = new();
    private readonly uint _streamIndex;
    private readonly Mp4PcmFormat? _rawPcm;
    private IMFSourceReader? _reader;
    private Mp4PcmFile? _pcmFile;
    private TimeSpan? _discardBefore;

    public uint SampleRate { get; }
    public uint Channels { get; }
    public TimeSpan Duration { get; }
    internal bool ReadsFileDirectly => _pcmFile != null;

    public unsafe AudioTrackReader(string path, uint streamIndex)
    {
        _ = MediaFoundationStarted.Value;
        PInvoke.MFCreateSourceReaderFromURL(path, null, out IMFSourceReader reader).ThrowOnFailure();
        _reader = reader;
        try
        {
            reader.SetStreamSelection(AllStreams, false);
            IMFMediaType nativeType = GetAudioNativeType(reader, streamIndex);
            try
            {
                _streamIndex = streamIndex;
                reader.SetStreamSelection(_streamIndex, true);

                if (TryDetectRawMp4Pcm(nativeType, out Mp4PcmFormat rawPcm))
                {
                    _rawPcm = rawPcm;
                    nativeType.GetUINT32(PInvoke.MF_MT_AUDIO_SAMPLES_PER_SECOND, out uint sampleRate);
                    nativeType.GetUINT32(PInvoke.MF_MT_AUDIO_NUM_CHANNELS, out uint channels);
                    SampleRate = sampleRate;
                    Channels = channels;
                }
                else
                {
                    PInvoke.MFCreateMediaType(out IMFMediaType pcm).ThrowOnFailure();
                    pcm.SetGUID(PInvoke.MF_MT_MAJOR_TYPE, PInvoke.MFMediaType_Audio);
                    pcm.SetGUID(PInvoke.MF_MT_SUBTYPE, PInvoke.MFAudioFormat_Float);
                    reader.SetCurrentMediaType(_streamIndex, null, pcm);
                    Marshal.ReleaseComObject(pcm);

                    reader.GetCurrentMediaType(_streamIndex, out IMFMediaType actual);
                    actual.GetUINT32(PInvoke.MF_MT_AUDIO_SAMPLES_PER_SECOND, out uint sampleRate);
                    actual.GetUINT32(PInvoke.MF_MT_AUDIO_NUM_CHANNELS, out uint channels);
                    Marshal.ReleaseComObject(actual);
                    SampleRate = sampleRate;
                    Channels = channels;
                }

                Duration = ReadDuration(reader);
                if (_rawPcm is Mp4PcmFormat format)
                    _pcmFile = OpenPcmFile(reader, path, streamIndex, format, Channels, SampleRate);
            }
            finally
            {
                Marshal.ReleaseComObject(nativeType);
            }
        }
        catch
        {
            Dispose();
            throw;
        }

        if (_pcmFile != null)
        {
            Marshal.ReleaseComObject(reader);
            _reader = null;
        }
    }

    /// <summary>Returns false at the end of the stream or after disposal.</summary>
    public bool TryRead(out byte[] pcm, out TimeSpan timestamp, out TimeSpan duration)
    {
        lock (_lock)
        {
            if (_pcmFile != null)
                return _pcmFile.TryRead(out pcm, out timestamp, out duration);
        }

        if (_rawPcm is Mp4PcmFormat rawFormat)
            return TryReadRawMp4Pcm(rawFormat, out pcm, out timestamp, out duration);

        lock (_lock)
        {
            while (_reader != null)
            {
                _reader.ReadSample(_streamIndex, 0, out _, out uint flags, out long time, out IMFSample? sample);
                if ((flags & (uint)MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                {
                    if (sample != null)
                        Marshal.ReleaseComObject(sample);
                    break;
                }

                if (sample == null)
                    continue;

                try
                {
                    sample.GetSampleDuration(out long sampleDuration);
                    timestamp = TimeSpan.FromTicks(time);
                    duration = TimeSpan.FromTicks(sampleDuration);
                    if (_discardBefore is TimeSpan target && timestamp + duration <= target)
                        continue;

                    pcm = CopyBuffer(sample);
                    if (_discardBefore is TimeSpan start && timestamp < start)
                        pcm = TrimLeadingFrames(pcm, start - timestamp, ref timestamp, ref duration);
                    _discardBefore = null;
                    return true;
                }
                finally
                {
                    Marshal.ReleaseComObject(sample);
                }
            }
        }

        pcm = [];
        timestamp = TimeSpan.Zero;
        duration = TimeSpan.Zero;
        return false;
    }

    // Only for layouts Mp4PcmFile can't read. ISO BMFF stores PCM as one audio frame per sample,
    // so coalesce into ~20 ms chunks.
    private bool TryReadRawMp4Pcm(Mp4PcmFormat format, out byte[] pcm, out TimeSpan timestamp, out TimeSpan duration)
    {
        int rawFrameBytes = (int)Channels * format.BytesPerSample;
        int outFrameBytes = (int)Channels * sizeof(float);
        int targetOutBytes = RawPcmBatchFrames * outFrameBytes;

        lock (_lock)
        {
            byte[]? output = null;
            int outOffset = 0;
            TimeSpan batchTimestamp = TimeSpan.Zero;

            while (_reader != null && outOffset < targetOutBytes)
            {
                _reader.ReadSample(_streamIndex, 0, out _, out uint flags, out long time, out IMFSample? sample);
                if ((flags & (uint)MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                {
                    if (sample != null)
                        Marshal.ReleaseComObject(sample);
                    break;
                }

                if (sample == null)
                    continue;

                try
                {
                    sample.GetSampleDuration(out long sampleDuration);
                    TimeSpan sampleTimestamp = TimeSpan.FromTicks(time);
                    TimeSpan sampleDur = TimeSpan.FromTicks(sampleDuration);
                    if (_discardBefore is TimeSpan target && sampleTimestamp + sampleDur <= target)
                        continue;

                    byte[] raw = CopyBuffer(sample);
                    int frames = raw.Length / rawFrameBytes;
                    if (frames == 0)
                        continue;

                    int convertedBytes = frames * outFrameBytes;
                    if (output == null)
                    {
                        output = new byte[Math.Max(targetOutBytes, convertedBytes)];
                        batchTimestamp = sampleTimestamp;
                    }
                    else if (outOffset + convertedBytes > output.Length)
                    {
                        Array.Resize(ref output, Math.Max(output.Length * 2, outOffset + convertedBytes));
                    }

                    outOffset += format.ConvertToFloat32(raw.AsSpan(0, frames * rawFrameBytes), output.AsSpan(outOffset, convertedBytes));
                }
                finally
                {
                    Marshal.ReleaseComObject(sample);
                }
            }

            if (output != null && outOffset > 0)
            {
                pcm = outOffset == output.Length ? output : output[..outOffset];
                timestamp = batchTimestamp;
                duration = TimeSpan.FromSeconds(outOffset / outFrameBytes / (double)SampleRate);
                if (_discardBefore is TimeSpan start && timestamp < start)
                    pcm = TrimLeadingFrames(pcm, start - timestamp, ref timestamp, ref duration);
                _discardBefore = null;
                return true;
            }
        }

        pcm = [];
        timestamp = TimeSpan.Zero;
        duration = TimeSpan.Zero;
        return false;
    }

    public unsafe void Seek(TimeSpan position)
    {
        lock (_lock)
        {
            _pcmFile?.Seek(position);
            if (_reader == null)
                return;

            var value = new PROPVARIANT();
            value.Anonymous.Anonymous.vt = VARENUM.VT_I8;
            value.Anonymous.Anonymous.Anonymous.hVal = Math.Max(0, position.Ticks);
            Guid timeFormat = Guid.Empty;
            _reader.SetCurrentPosition(&timeFormat, in value);
            // Containers seek to the previous cluster or sync point (MKV can land seconds
            // early), so samples before the target are dropped here.
            _discardBefore = TimeSpan.FromTicks(Math.Max(0, position.Ticks));
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _pcmFile?.Dispose();
            _pcmFile = null;
            if (_reader == null)
                return;

            Marshal.ReleaseComObject(_reader);
            _reader = null;
        }
    }

    private static unsafe byte[] CopyBuffer(IMFSample sample)
    {
        sample.ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
        try
        {
            byte* data;
            uint maxLength;
            uint length;
            buffer.Lock(&data, &maxLength, &length);
            try
            {
                return new ReadOnlySpan<byte>(data, (int)length).ToArray();
            }
            finally
            {
                buffer.Unlock();
            }
        }
        finally
        {
            Marshal.ReleaseComObject(buffer);
        }
    }

    private byte[] TrimLeadingFrames(byte[] pcm, TimeSpan skip, ref TimeSpan timestamp, ref TimeSpan duration)
    {
        int frameBytes = (int)Channels * sizeof(float);
        int skipFrames = (int)Math.Round(skip.TotalSeconds * SampleRate);
        int skipBytes = Math.Min(pcm.Length, skipFrames * frameBytes);
        TimeSpan skipped = TimeSpan.FromSeconds(skipBytes / frameBytes / (double)SampleRate);
        timestamp += skipped;
        duration -= skipped;
        return pcm[skipBytes..];
    }

    private static IMFMediaType GetAudioNativeType(IMFSourceReader reader, uint streamIndex)
    {
        IMFMediaType type;
        try
        {
            reader.GetNativeMediaType(streamIndex, 0, out type);
        }
        catch (COMException ex) when (ex.HResult == MF_E_INVALIDSTREAMNUMBER)
        {
            throw new ArgumentOutOfRangeException(nameof(streamIndex), $"Stream {streamIndex} does not exist.");
        }

        type.GetGUID(PInvoke.MF_MT_MAJOR_TYPE, out Guid majorType);
        if (majorType != PInvoke.MFMediaType_Audio)
        {
            Marshal.ReleaseComObject(type);
            throw new ArgumentOutOfRangeException(nameof(streamIndex), $"Stream {streamIndex} is not audio.");
        }

        return type;
    }

    private static Mp4PcmFile? OpenPcmFile(IMFSourceReader reader, string path, uint streamIndex, Mp4PcmFormat format, uint channels, uint sampleRate)
    {
        int pcmIndex = 0;
        int pcmCount = 0;
        for (uint stream = 0; ; stream++)
        {
            IMFMediaType type;
            try
            {
                reader.GetNativeMediaType(stream, 0, out type);
            }
            catch (COMException ex) when (ex.HResult == MF_E_INVALIDSTREAMNUMBER)
            {
                break;
            }

            type.GetGUID(PInvoke.MF_MT_SUBTYPE, out Guid subtype);
            Marshal.ReleaseComObject(type);
            if (!Mp4PcmFormat.IsPcmSubtype(subtype))
                continue;

            if (stream < streamIndex)
                pcmIndex++;
            pcmCount++;
        }

        return Mp4PcmFile.TryOpen(path, pcmIndex, pcmCount, format, channels, sampleRate);
    }

    private static unsafe bool TryDetectRawMp4Pcm(IMFMediaType nativeType, out Mp4PcmFormat format)
    {
        nativeType.GetGUID(PInvoke.MF_MT_SUBTYPE, out Guid subtype);
        uint fallbackBits = 0;
        try
        {
            nativeType.GetUINT32(PInvoke.MF_MT_AUDIO_BITS_PER_SAMPLE, out fallbackBits);
        }
        catch (COMException)
        {
        }

        byte[] sampleDescription = [];
        try
        {
            nativeType.GetBlobSize(PInvoke.MF_MT_MPEG4_SAMPLE_DESCRIPTION, out uint blobSize);
            if (blobSize > 0)
            {
                sampleDescription = new byte[blobSize];
                Guid key = PInvoke.MF_MT_MPEG4_SAMPLE_DESCRIPTION;
                nativeType.GetBlob(&key, sampleDescription, blobSize, null);
            }
        }
        catch (COMException)
        {
        }

        return Mp4PcmFormat.TryDetect(subtype, sampleDescription, fallbackBits, out format);
    }

    private static TimeSpan ReadDuration(IMFSourceReader reader)
    {
        try
        {
            reader.GetPresentationAttribute(MediaSourceStream, PInvoke.MF_PD_DURATION, out PROPVARIANT value);
            return TimeSpan.FromTicks((long)value.Anonymous.Anonymous.Anonymous.uhVal);
        }
        catch (COMException)
        {
            return TimeSpan.Zero;
        }
    }
}
