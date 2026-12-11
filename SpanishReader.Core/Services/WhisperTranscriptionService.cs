using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using NAudio.FileFormats.Wav;
using NAudio.Wave;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using Whisper.net;

namespace SpanishReader.Core.Services;

public sealed class WhisperTranscriptionService : ISpanishTranscriptionService
{
    private static readonly Guid PcmSubFormat = new("00000001-0000-0010-8000-00aa00389b71");

    public async IAsyncEnumerable<TranscriptionSegment> TranscribeAsync(string modelPath, Stream normalizedWave,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ArgumentNullException.ThrowIfNull(normalizedWave);
        if (!normalizedWave.CanRead || !normalizedWave.CanSeek)
            throw new ArgumentException("The WAV stream must be readable and seekable.", nameof(normalizedWave));

        cancellationToken.ThrowIfCancellationRequested();
        var samples = await ReadNormalizedSamplesAsync(normalizedWave, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        // Load the model only after checking the input. Keep it alive until the processor has stopped.
        using var factory = WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = false });
        using var inferenceCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using var processor = factory.CreateBuilder().WithLanguage("es").Build();
        try
        {
            await foreach (var segment in processor.ProcessAsync(samples, inferenceCancellation.Token).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new TranscriptionSegment(segment.Start, segment.End, segment.Text);
            }
        }
        finally
        {
            // A consumer can break without cancelling its token. Signal native inference before
            // DisposeAsync waits for the processor to stop.
            inferenceCancellation.Cancel();
        }
    }

    internal static async Task<float[]> ReadNormalizedSamplesAsync(Stream normalizedWave, CancellationToken cancellationToken)
    {
        // NAudio skips RIFF padding bytes that the Whisper.NET 1.9.1 WAV reader misses.
        // Pass only the decoded samples so ancillary chunks never reach Whisper.
        var reader = new WaveFileChunkReader();
        reader.ReadWaveHeader(normalizedWave);
        var format = reader.WaveFormat;
        // WAVE_FORMAT_EXTENSIBLE stores the subformat GUID after the 2-byte valid bit
        // count and the 4-byte channel mask.
        bool isPcm = format.Encoding == WaveFormatEncoding.Pcm ||
            (format is WaveFormatExtraData { Encoding: WaveFormatEncoding.Extensible, ExtraSize: >= 22 } extended &&
                new Guid(extended.ExtraData.AsSpan(6, 16)) == PcmSubFormat);
        if (!isPcm || format.SampleRate != 16_000 || format.Channels != 1 ||
            format.BitsPerSample != 16 || format.BlockAlign != sizeof(short))
        {
            throw new InvalidDataException("Whisper requires a 16 kHz mono 16-bit PCM WAV.");
        }

        long dataLength = reader.DataChunkLength;
        if (dataLength <= 0 || dataLength % sizeof(short) != 0 ||
            dataLength > normalizedWave.Length - reader.DataChunkPosition ||
            dataLength / sizeof(short) > Array.MaxLength)
        {
            throw new InvalidDataException("The WAV data chunk has an invalid length.");
        }

        normalizedWave.Position = reader.DataChunkPosition;
        var samples = new float[(int)(dataLength / sizeof(short))];
        var pcm = new byte[16 * 1024];
        for (int offset = 0; offset < samples.Length;)
        {
            int count = Math.Min(samples.Length - offset, pcm.Length / sizeof(short));
            await normalizedWave.ReadExactlyAsync(pcm.AsMemory(0, count * sizeof(short)), cancellationToken)
                .ConfigureAwait(false);
            for (int index = 0; index < count; index++)
            {
                samples[offset + index] = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(index * sizeof(short))) / 32768f;
            }
            offset += count;
        }
        return samples;
    }
}
