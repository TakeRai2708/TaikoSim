using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace TakeAudio;

internal readonly record struct EndpointFormat(int Rate, int Channels, int BlockAlign, bool IsFloat)
{
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly Guid PcmSubFormat = new("00000001-0000-0010-8000-00aa00389b71");

    internal static EndpointFormat Read(ReadOnlySpan<byte> format)
    {
        if (format.Length < 18)
            throw new NotSupportedException("WAVEFORMATEX が途中で終わっています。");

        int tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
        int channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]);
        int rate = BinaryPrimitives.ReadInt32LittleEndian(format[4..]);
        int align = BinaryPrimitives.ReadUInt16LittleEndian(format[12..]);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
        uint mask = 0;
        if (tag == 0xfffe)
        {
            if (format.Length < 40 || BinaryPrimitives.ReadUInt16LittleEndian(format[16..]) < 22
                || BinaryPrimitives.ReadUInt16LittleEndian(format[18..]) != bits)
                throw new NotSupportedException("この WAVEFORMATEXTENSIBLE には対応していません。");

            mask = BinaryPrimitives.ReadUInt32LittleEndian(format[20..]);
            Guid subFormat = new(format[24..40]);
            tag = subFormat == FloatSubFormat ? 3 : subFormat == PcmSubFormat ? 1 : 0;
        }

        bool supportedEncoding = (tag, bits) is (3, 32) or (1, 16);
        bool hasFrontStereo = channels == 2 && mask == 0 || (mask & 3) == 3;
        if (!supportedEncoding || channels is < 1 or > 32 || rate <= 0
            || align != channels * (bits / 8) || (channels > 1 && !hasFrontStereo))
            throw new NotSupportedException($"出力形式に未対応です（tag={tag}, {rate} Hz, {channels} ch, {bits} bit, mask=0x{mask:X}）。");

        return new EndpointFormat(rate, channels, align, tag == 3);
    }

    internal void Write(ReadOnlySpan<float> stereo, Span<byte> destination)
    {
        if (IsFloat && Channels == 2)
        {
            stereo.CopyTo(MemoryMarshal.Cast<byte, float>(destination));
            return;
        }

        destination.Clear();
        if (IsFloat)
        {
            Span<float> samples = MemoryMarshal.Cast<byte, float>(destination);
            for (int i = 0, frame = 0; i < stereo.Length; i += 2, frame += Channels)
            {
                samples[frame] = Channels == 1 ? (stereo[i] + stereo[i + 1]) * 0.5f : stereo[i];
                if (Channels > 1)
                    samples[frame + 1] = stereo[i + 1];
            }
            return;
        }

        Span<short> pcm = MemoryMarshal.Cast<byte, short>(destination);
        for (int i = 0, frame = 0; i < stereo.Length; i += 2, frame += Channels)
        {
            pcm[frame] = ToPcm16(Channels == 1 ? (stereo[i] + stereo[i + 1]) * 0.5f : stereo[i]);
            if (Channels > 1)
                pcm[frame + 1] = ToPcm16(stereo[i + 1]);
        }
    }

    private static short ToPcm16(float value) =>
        (short)Math.Clamp((int)MathF.Round(value * 32768), short.MinValue, short.MaxValue);
}
