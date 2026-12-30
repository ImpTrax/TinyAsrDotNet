using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace ImpTrax.TinyAsr.Net;

public static class WavReader
{
    public static IAsyncEnumerable<ReadOnlyMemory<float>> ReadAsync(Stream stream, CancellationToken cancellationToken = default) =>
        Audio.Wav(stream, cancellationToken);
}

internal static class Audio
{
    internal const int ChunkSize = 8000;

    internal static void Validate(ReadOnlySpan<float> samples)
    {
        foreach (var sample in samples)
            if (!float.IsFinite(sample) || sample < -1 || sample > 1)
                throw new ArgumentOutOfRangeException(nameof(samples), "Samples must be finite and in [-1, 1].");
    }

    internal static async IAsyncEnumerable<ReadOnlyMemory<float>> Chunks(ReadOnlyMemory<float> samples,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        while (!samples.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(samples.Length, ChunkSize);
            yield return samples[..count];
            samples = samples[count..];
            await Task.Yield();
        }
    }

    internal static async IAsyncEnumerable<ReadOnlyMemory<float>> Wav(Stream stream,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead) throw new ArgumentException("A readable WAV stream is required.", nameof(stream));
        var header = new byte[12];
        await stream.ReadExactlyAsync(header, cancellationToken);
        if (!header.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !header.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Expected a RIFF/WAVE file.");
        long remaining = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) - 4L;
        int frameSize = 0, channels = 0, format = 0;
        var buffer = new byte[ChunkSize * 8];
        while (remaining >= 8)
        {
            await stream.ReadExactlyAsync(header.AsMemory(0, 8), cancellationToken);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
            long padded = size + (size & 1);
            remaining -= 8 + padded;
            if (remaining < 0) throw new InvalidDataException("WAV chunk exceeds the RIFF size.");
            if (header.AsSpan(0, 4).SequenceEqual("fmt "u8))
            {
                if (size < 16) throw new InvalidDataException("Incomplete WAV format.");
                await stream.ReadExactlyAsync(buffer.AsMemory(0, 16), cancellationToken);
                format = BinaryPrimitives.ReadUInt16LittleEndian(buffer);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(2));
                if (BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4)) != 16000)
                    throw new InvalidDataException("Expected 16 kHz WAV audio. Resample the input to 16000 Hz.");
                var bits = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(14));
                frameSize = channels * (bits / 8);
                if (channels is not (1 or 2) || (format, bits) is not ((1, 16) or (3, 32)) ||
                    frameSize != BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(12)))
                    throw new InvalidDataException("Expected mono or stereo PCM16 or float32 WAV audio.");
                padded -= 16;
            }
            else if (header.AsSpan(0, 4).SequenceEqual("data"u8))
            {
                if (frameSize == 0 || size % frameSize != 0)
                    throw new InvalidDataException("WAV data requires a valid format and complete frames.");
                while (size > 0)
                {
                    int count = (int)Math.Min(size / frameSize, ChunkSize);
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, count * frameSize), cancellationToken);
                    yield return Decode(buffer, count, channels, format);
                    size -= count * frameSize;
                }
                yield break;
            }

            while (padded > 0)
            {
                int count = (int)Math.Min(padded, buffer.Length);
                await stream.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken);
                padded -= count;
            }
        }
        throw new InvalidDataException("WAV data chunk is missing.");
    }

    private static float[] Decode(byte[] bytes, int count, int channels, int format)
    {
        var samples = new float[count];
        int width = format == 1 ? 2 : 4;
        int offset = 0;
        for (int i = 0; i < count; i++)
        {
            for (int channel = 0; channel < channels; channel++)
            {
                var value = format == 1 ? BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(offset)) / 32768f
                    : BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset));
                if (!float.IsFinite(value) || value < -1 || value > 1)
                    throw new InvalidDataException("WAV samples must be finite and in [-1, 1].");
                samples[i] += value / channels;
                offset += width;
            }
        }
        return samples;
    }
}
