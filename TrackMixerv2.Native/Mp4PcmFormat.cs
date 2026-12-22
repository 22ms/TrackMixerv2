using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace TrackMixerv2;

internal readonly record struct Mp4PcmFormat(bool IsFloat, bool IsLittleEndian, int BitsPerSample)
{
    // MF's MP4 source exposes ISO/IEC 23003-5 'fpcm' and 'ipcm' sample entries as raw FourCC GUIDs.
    private static readonly Guid FpcmSubtype = new("6670636D-767A-494D-B478-F29D25DC9037");
    private static readonly Guid IpcmSubtype = new("6970636D-767A-494D-B478-F29D25DC9037");

    public static bool IsPcmSubtype(Guid subtype) => subtype == FpcmSubtype || subtype == IpcmSubtype;

    public int BytesPerSample => BitsPerSample / 8;

    public static bool TryDetect(Guid subtype, ReadOnlySpan<byte> sampleDescription, uint fallbackBitsPerSample, out Mp4PcmFormat format)
    {
        bool isFloat;
        if (subtype == FpcmSubtype)
            isFloat = true;
        else if (subtype == IpcmSubtype)
            isFloat = false;
        else
        {
            format = default;
            return false;
        }

        if (!TryParsePcmConfig(sampleDescription, out bool littleEndian, out int bits))
        {
            littleEndian = true;
            bits = isFloat ? 32 : (int)fallbackBitsPerSample;
        }

        bool supported = isFloat
            ? bits is 32 or 64
            : bits is 16 or 24 or 32;
        if (!supported)
        {
            format = default;
            return false;
        }

        format = new Mp4PcmFormat(isFloat, littleEndian, bits);
        return true;
    }

    public int ConvertToFloat32(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        int bytesPerSample = BytesPerSample;
        int sampleCount = source.Length / bytesPerSample;
        Span<float> floats = MemoryMarshal.Cast<byte, float>(destination);

        if (IsFloat)
        {
            if (BitsPerSample == 32)
            {
                if (IsLittleEndian && BitConverter.IsLittleEndian)
                {
                    source[..(sampleCount * 4)].CopyTo(destination);
                }
                else
                {
                    for (int i = 0; i < sampleCount; i++)
                    {
                        ReadOnlySpan<byte> s = source.Slice(i * 4, 4);
                        floats[i] = IsLittleEndian
                            ? BinaryPrimitives.ReadSingleLittleEndian(s)
                            : BinaryPrimitives.ReadSingleBigEndian(s);
                    }
                }
            }
            else
            {
                for (int i = 0; i < sampleCount; i++)
                {
                    ReadOnlySpan<byte> s = source.Slice(i * 8, 8);
                    floats[i] = (float)(IsLittleEndian
                        ? BinaryPrimitives.ReadDoubleLittleEndian(s)
                        : BinaryPrimitives.ReadDoubleBigEndian(s));
                }
            }
        }
        else if (BitsPerSample == 16)
        {
            const float scale = 1f / 32768f;
            for (int i = 0; i < sampleCount; i++)
            {
                ReadOnlySpan<byte> s = source.Slice(i * 2, 2);
                short v = IsLittleEndian
                    ? BinaryPrimitives.ReadInt16LittleEndian(s)
                    : BinaryPrimitives.ReadInt16BigEndian(s);
                floats[i] = v * scale;
            }
        }
        else if (BitsPerSample == 24)
        {
            const float scale = 1f / 8388608f;
            for (int i = 0; i < sampleCount; i++)
            {
                int o = i * 3;
                int v = IsLittleEndian
                    ? ((sbyte)source[o + 2] << 16) | (source[o + 1] << 8) | source[o]
                    : ((sbyte)source[o] << 16) | (source[o + 1] << 8) | source[o + 2];
                floats[i] = v * scale;
            }
        }
        else
        {
            const double scale = 1.0 / 2147483648.0;
            for (int i = 0; i < sampleCount; i++)
            {
                ReadOnlySpan<byte> s = source.Slice(i * 4, 4);
                int v = IsLittleEndian
                    ? BinaryPrimitives.ReadInt32LittleEndian(s)
                    : BinaryPrimitives.ReadInt32BigEndian(s);
                floats[i] = (float)(v * scale);
            }
        }

        return sampleCount * sizeof(float);
    }

    // Walks the stsd box's first AudioSampleEntry to find the ISO/IEC 23003-5 'pcmC' box.
    internal static bool TryParsePcmConfig(ReadOnlySpan<byte> stsd, out bool littleEndian, out int bitsPerSample)
    {
        littleEndian = true;
        bitsPerSample = 0;
        if (stsd.Length < 16 || !stsd.Slice(4, 4).SequenceEqual("stsd"u8))
            return false;

        int entryOffset = 16;
        if (stsd.Length < entryOffset + 36)
            return false;

        int entrySize = (int)BinaryPrimitives.ReadUInt32BigEndian(stsd.Slice(entryOffset, 4));
        int entryEnd = Math.Min(stsd.Length, entryOffset + entrySize);
        ushort version = BinaryPrimitives.ReadUInt16BigEndian(stsd.Slice(entryOffset + 16, 2));
        int childOffset = entryOffset + version switch
        {
            1 => 52,
            2 => 72,
            _ => 36,
        };

        while (childOffset + 8 <= entryEnd)
        {
            int boxSize = (int)BinaryPrimitives.ReadUInt32BigEndian(stsd.Slice(childOffset, 4));
            if (boxSize < 8 || childOffset + boxSize > entryEnd)
                break;

            if (stsd.Slice(childOffset + 4, 4).SequenceEqual("pcmC"u8) && boxSize >= 14)
            {
                littleEndian = (stsd[childOffset + 12] & 1) != 0;
                bitsPerSample = stsd[childOffset + 13];
                return true;
            }

            childOffset += boxSize;
        }

        return false;
    }
}
