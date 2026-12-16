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

    public IAsyncEnumerable<TranscriptionSegment> TranscribeAsync(string modelPath, Stream normalizedWave,
        CancellationToken cancellationToken = default) =>
        TranscribeAsync(modelPath, ReadWaveWindowsAsync(normalizedWave, cancellationToken), cancellationToken);

    public async IAsyncEnumerable<TranscriptionSegment> TranscribeAsync(string modelPath, IAsyncEnumerable<PodcastAudioWindow> audio,
        [EnumeratorCancellation] CancellationToken cancellationToken = default, int? gpuDevice = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        ArgumentNullException.ThrowIfNull(audio);
        cancellationToken.ThrowIfCancellationRequested();

        // Decode the first window before loading the model, and keep the decoder open for the job.
        await using var windows = WhisperAudioWindow.WithContextAsync(audio, cancellationToken).GetAsyncEnumerator();
        if (!await windows.MoveNextAsync().ConfigureAwait(false))
            throw new InvalidDataException("The podcast audio contains no samples.");
        cancellationToken.ThrowIfCancellationRequested();

        if (!gpuDevice.HasValue)
            WhisperVulkanRuntime.TrackAdapterChanges();
        using var gpu = gpuDevice is int index ? VulkanWhisperProcessor.Open(modelPath, index) : null;
        using var factory = gpu is null
            ? WhisperFactory.FromPath(modelPath, new WhisperFactoryOptions { UseGpu = false }) : null;
        using var inferenceCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await using var processor = factory?.CreateBuilder().WithLanguage("es").WithTokenTimestamps().Build();
        try
        {
            TimeSpan? previousDecodeEnd = null;
            TimeSpan committedThrough = TimeSpan.Zero;
            TranscriptionSegment? committedContext = null;
            bool sharesPreviousAudio = false;
            List<WhisperSegmentWindow.TimedWord> previousTail = [];
            do
            {
                var window = windows.Current;
                cancellationToken.ThrowIfCancellationRequested();
                bool adjacent = previousDecodeEnd == window.OwnedStart;
                bool reconcileStart = adjacent && sharesPreviousAudio;
                if (!reconcileStart)
                    committedContext = null;
                var previous = committedContext;
                if (adjacent)
                    window = window with { OwnedStart = committedThrough };

                TimeSpan originalEnd = window.OwnedEnd;
                previousDecodeEnd = originalEnd;
                sharesPreviousAudio = window.NextWindowStart.HasValue;
                if (window.OwnedStart >= originalEnd)
                    continue;

                var nextTail = new List<WhisperSegmentWindow.TimedWord>();
                var stream = gpu is null ? processor!.ProcessAsync(window.Samples, inferenceCancellation.Token)
                    : gpu.ProcessAsync(window.Samples, inferenceCancellation.Token);
                await using var segments = stream.GetAsyncEnumerator();
                bool hasSegment = await segments.MoveNextAsync().ConfigureAwait(false);
                if (reconcileStart && (previous is not null || previousTail.Count != 0))
                {
                    // Buffer only the leading overlap so word matches can cross native
                    // segment breaks. Keep streaming the rest of the window as before.
                    var leading = new List<SegmentData>();
                    TimeSpan leadingLimit = window.OwnedStart - window.Start + WhisperSegmentWindow.SeamTolerance;
                    while (hasSegment && segments.Current.Start < leadingLimit)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var segment = segments.Current;
                        leading.Add(segment);
                        if (window.OwnedEnd == originalEnd)
                            window = WhisperSegmentWindow.KeepCompleteSegment(segment, window);
                        WhisperSegmentWindow.CaptureTail(segment, window, nextTail);
                        hasSegment = await segments.MoveNextAsync().ConfigureAwait(false);
                    }
                    foreach (var clipped in WhisperSegmentWindow.Reconcile(leading, window, previous, previousTail))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        committedContext = WhisperSegmentWindow.AppendCommitted(committedContext, clipped);
                        yield return clipped;
                    }
                }
                while (hasSegment)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var segment = segments.Current;
                    if (window.OwnedEnd == originalEnd)
                        window = WhisperSegmentWindow.KeepCompleteSegment(segment, window);
                    WhisperSegmentWindow.CaptureTail(segment, window, nextTail);
                    if (WhisperSegmentWindow.Clip(segment, window) is { } clipped)
                    {
                        committedContext = WhisperSegmentWindow.AppendCommitted(committedContext, clipped);
                        yield return clipped;
                    }
                    hasSegment = await segments.MoveNextAsync().ConfigureAwait(false);
                }
                committedThrough = window.OwnedEnd;
                previousTail = nextTail;
            }
            while (await windows.MoveNextAsync().ConfigureAwait(false));
        }
        finally
        {
            // A consumer can break without cancelling its token. Signal native inference before
            // DisposeAsync waits for the processor to stop.
            inferenceCancellation.Cancel();
        }
    }

    internal static async IAsyncEnumerable<PodcastAudioWindow> ReadWaveWindowsAsync(Stream normalizedWave,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(normalizedWave);
        if (!normalizedWave.CanRead || !normalizedWave.CanSeek)
            throw new ArgumentException("The WAV stream must be readable and seekable.", nameof(normalizedWave));
        cancellationToken.ThrowIfCancellationRequested();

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
        if (!isPcm || format.SampleRate != PodcastAudioWindow.SampleRate || format.Channels != 1 ||
            format.BitsPerSample != 16 || format.BlockAlign != sizeof(short))
        {
            throw new InvalidDataException("Whisper requires a 16 kHz mono 16-bit PCM WAV.");
        }

        long dataLength = reader.DataChunkLength;
        if (dataLength <= 0 || dataLength % sizeof(short) != 0 ||
            dataLength > normalizedWave.Length - reader.DataChunkPosition)
        {
            throw new InvalidDataException("The WAV data chunk has an invalid length.");
        }

        normalizedWave.Position = reader.DataChunkPosition;
        long sampleCount = dataLength / sizeof(short);
        var samples = new float[(int)Math.Min(sampleCount, PodcastAudioWindow.MaxSamples)];
        var pcm = new byte[16 * 1024];
        for (long start = 0; start < sampleCount; start += samples.Length)
        {
            int windowLength = (int)Math.Min(sampleCount - start, samples.Length);
            for (int offset = 0; offset < windowLength;)
            {
                int count = Math.Min(windowLength - offset, pcm.Length / sizeof(short));
                await normalizedWave.ReadExactlyAsync(pcm.AsMemory(0, count * sizeof(short)), cancellationToken)
                    .ConfigureAwait(false);
                for (int index = 0; index < count; index++)
                    samples[offset + index] = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(index * sizeof(short))) / 32768f;
                offset += count;
            }
            yield return new PodcastAudioWindow(start, samples.AsMemory(0, windowLength));
        }
    }
}
