using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace TrackMixerv2;

/// <summary>
/// Reads one PCM track of an MP4 straight from the file, using the chunk offsets in its moov box.
/// Media Foundation delivers these tracks one audio frame per sample, 48,000 calls per second,
/// which is too slow to play several at once.
/// </summary>
internal sealed class Mp4PcmFile : IDisposable
{
    private const int FramesPerRead = 1024;
    private const long MaxMoovBytes = 256 * 1024 * 1024;

    private readonly SafeFileHandle _file;
    private readonly Mp4PcmFormat _format;
    private readonly int _channels;
    private readonly uint _sampleRate;
    private readonly long[] _chunkOffsets;
    /// <summary>First frame of each chunk, plus the total frame count at the end.</summary>
    private readonly long[] _chunkStarts;
    private long _frame;

    private Mp4PcmFile(SafeFileHandle file, Mp4PcmFormat format, int channels, uint sampleRate, long[] chunkOffsets, long[] chunkStarts)
    {
        _file = file;
        _format = format;
        _channels = channels;
        _sampleRate = sampleRate;
        _chunkOffsets = chunkOffsets;
        _chunkStarts = chunkStarts;
    }

    /// <summary>
    /// <paramref name="pcmIndex"/> counts only the PCM tracks, in Media Foundation's order, which
    /// is the reverse of the file's. Returns null for layouts this does not read, such as
    /// fragmented files.
    /// </summary>
    public static Mp4PcmFile? TryOpen(string path, int pcmIndex, int pcmCount, Mp4PcmFormat format, uint channels, uint sampleRate)
    {
        SafeFileHandle? file = null;
        try
        {
            file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[]? moov = ReadMoov(file);
            if (moov != null
                && FindPcmTrack(moov, pcmIndex, pcmCount) is byte[] mdia
                && TryReadChunks(mdia, (int)channels * format.BytesPerSample, sampleRate, out long[] offsets, out long[] starts))
            {
                var result = new Mp4PcmFile(file, format, (int)channels, sampleRate, offsets, starts);
                file = null;
                return result;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            // Unreadable or malformed (a bad size slices out of range): Media Foundation gets to try.
        }
        finally
        {
            file?.Dispose();
        }

        return null;
    }

    public bool TryRead(out byte[] pcm, out TimeSpan timestamp, out TimeSpan duration)
    {
        int frameBytes = _channels * _format.BytesPerSample;
        int frames = (int)Math.Min(FramesPerRead, _chunkStarts[^1] - _frame);
        byte[] raw = new byte[frames * frameBytes];
        int filled = 0;
        while (filled < raw.Length)
        {
            long frame = _frame + filled / frameBytes;
            int chunk = FindChunk(frame);
            int wanted = (int)Math.Min(raw.Length - filled, (_chunkStarts[chunk + 1] - frame) * frameBytes);
            long offset = _chunkOffsets[chunk] + (frame - _chunkStarts[chunk]) * frameBytes;
            int read = ReadFully(_file, raw.AsSpan(filled, wanted), offset);
            filled += read;
            if (read < wanted)
                break;
        }

        frames = filled / frameBytes;
        pcm = new byte[frames * _channels * sizeof(float)];
        _format.ConvertToFloat32(raw.AsSpan(0, frames * frameBytes), pcm);
        timestamp = TimeOf(_frame);
        duration = TimeOf(_frame + frames) - timestamp;
        _frame += frames;
        return frames > 0;
    }

    public void Seek(TimeSpan position) =>
        _frame = Math.Clamp((long)Math.Round(position.TotalSeconds * _sampleRate), 0, _chunkStarts[^1]);

    public void Dispose() => _file.Dispose();

    private TimeSpan TimeOf(long frame) => TimeSpan.FromTicks(frame * TimeSpan.TicksPerSecond / _sampleRate);

    private int FindChunk(long frame)
    {
        int index = Array.BinarySearch(_chunkStarts, frame);
        return index >= 0 ? index : ~index - 1;
    }

    private static int ReadFully(SafeFileHandle file, Span<byte> buffer, long offset)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = RandomAccess.Read(file, buffer[total..], offset + total);
            if (read == 0)
                break;
            total += read;
        }

        return total;
    }

    private static byte[]? ReadMoov(SafeFileHandle file)
    {
        long length = RandomAccess.GetLength(file);
        byte[] header = new byte[16];
        for (long offset = 0; offset + 8 <= length;)
        {
            int headerBytes = ReadFully(file, header, offset);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            int headerSize = 8;
            if (size == 1 && headerBytes == 16)
            {
                size = BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(8));
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = length - offset;
            }

            if (size < headerSize || size > length - offset)
                return null;

            if (header.AsSpan(4, 4).SequenceEqual("moov"u8))
            {
                if (size > MaxMoovBytes)
                    return null;
                byte[] moov = new byte[size - headerSize];
                return ReadFully(file, moov, offset + headerSize) == moov.Length ? moov : null;
            }

            offset += size;
        }

        return null;
    }

    private static byte[]? FindPcmTrack(ReadOnlySpan<byte> moov, int pcmIndex, int pcmCount)
    {
        // mvex means the rest of the audio is listed in moof boxes, not here.
        if (!FindBox(moov, "mvex"u8).IsEmpty)
            return null;

        var tracks = new List<byte[]>();
        while (NextBox(ref moov, out ReadOnlySpan<byte> type, out ReadOnlySpan<byte> trak))
        {
            if (!type.SequenceEqual("trak"u8))
                continue;

            ReadOnlySpan<byte> mdia = FindBox(trak, "mdia"u8);
            ReadOnlySpan<byte> stsd = FindBox(SampleTable(mdia), "stsd"u8);
            if (stsd.Length >= 16 && (stsd.Slice(12, 4).SequenceEqual("fpcm"u8) || stsd.Slice(12, 4).SequenceEqual("ipcm"u8)))
                tracks.Add(mdia.ToArray());
        }

        return tracks.Count == pcmCount ? tracks[pcmCount - 1 - pcmIndex] : null;
    }

    private static ReadOnlySpan<byte> SampleTable(ReadOnlySpan<byte> mdia) =>
        FindBox(FindBox(mdia, "minf"u8), "stbl"u8);

    private static bool TryReadChunks(ReadOnlySpan<byte> mdia, int frameBytes, uint sampleRate, out long[] offsets, out long[] starts)
    {
        offsets = [];
        starts = [];
        ReadOnlySpan<byte> mdhd = FindBox(mdia, "mdhd"u8);
        ReadOnlySpan<byte> stbl = SampleTable(mdia);
        ReadOnlySpan<byte> stsz = FindBox(stbl, "stsz"u8);
        ReadOnlySpan<byte> stts = FindBox(stbl, "stts"u8);
        ReadOnlySpan<byte> stsc = FindBox(stbl, "stsc"u8);
        ReadOnlySpan<byte> stco = FindBox(stbl, "stco"u8);
        ReadOnlySpan<byte> co64 = FindBox(stbl, "co64"u8);
        ReadOnlySpan<byte> chunkTable = co64.IsEmpty ? stco : co64;
        if (mdhd.IsEmpty || stsz.IsEmpty || stts.IsEmpty || stsc.IsEmpty || chunkTable.IsEmpty)
            return false;

        uint timescale = ReadUInt32(mdhd, mdhd[0] == 1 ? 20 : 12);
        if (timescale != sampleRate || ReadUInt32(stsz, 4) != frameBytes)
            return false;

        int timeRuns = checked((int)ReadUInt32(stts, 4));
        for (int i = 0; i < timeRuns; i++)
        {
            if (ReadUInt32(stts, 12 + i * 8) != 1)
                return false;
        }

        int entrySize = co64.IsEmpty ? 4 : 8;
        int chunkCount = checked((int)ReadUInt32(chunkTable, 4));
        int runCount = checked((int)ReadUInt32(stsc, 4));
        if (chunkCount == 0 || runCount == 0 || chunkCount > (chunkTable.Length - 8) / entrySize || ReadUInt32(stsc, 8) != 1)
            return false;

        offsets = new long[chunkCount];
        starts = new long[chunkCount + 1];
        int run = 0;
        for (int chunk = 0; chunk < chunkCount; chunk++)
        {
            // stsc lists runs of equally sized chunks by their first chunk, counted from 1.
            if (run + 1 < runCount && ReadUInt32(stsc, 8 + (run + 1) * 12) == chunk + 1)
                run++;
            uint framesInChunk = ReadUInt32(stsc, 12 + run * 12);
            if (framesInChunk == 0)
                return false;

            ReadOnlySpan<byte> entry = chunkTable.Slice(8 + chunk * entrySize, entrySize);
            offsets[chunk] = entrySize == 8
                ? BinaryPrimitives.ReadInt64BigEndian(entry)
                : BinaryPrimitives.ReadUInt32BigEndian(entry);
            starts[chunk + 1] = starts[chunk] + framesInChunk;
        }

        return starts[^1] == ReadUInt32(stsz, 8);
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(data.Slice(offset, 4));

    private static ReadOnlySpan<byte> FindBox(ReadOnlySpan<byte> data, ReadOnlySpan<byte> wanted)
    {
        while (NextBox(ref data, out ReadOnlySpan<byte> type, out ReadOnlySpan<byte> content))
        {
            if (type.SequenceEqual(wanted))
                return content;
        }

        return default;
    }

    private static bool NextBox(scoped ref ReadOnlySpan<byte> data, out ReadOnlySpan<byte> type, out ReadOnlySpan<byte> content)
    {
        type = default;
        content = default;
        if (data.Length < 8)
            return false;

        int size = checked((int)ReadUInt32(data, 0));
        if (size < 8)
            return false;

        type = data.Slice(4, 4);
        content = data[8..size];
        data = data[size..];
        return true;
    }
}
