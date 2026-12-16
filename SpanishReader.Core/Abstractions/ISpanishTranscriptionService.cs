using SpanishReader.Core.Models;

namespace SpanishReader.Core.Abstractions;

public interface ISpanishTranscriptionService
{
    /// <summary>Transcribes Spanish speech into timed Spanish segments using the supplied local model.</summary>
    /// <param name="modelPath">Path to a multilingual Whisper model file.</param>
    /// <param name="normalizedWave">A readable, seekable, caller-owned 16 kHz mono 16-bit PCM WAV stream positioned at its beginning.</param>
    /// <param name="cancellationToken">Cancels enumeration and requests cancellation of native processing.</param>
    IAsyncEnumerable<TranscriptionSegment> TranscribeAsync(string modelPath, Stream normalizedWave,
        CancellationToken cancellationToken = default);

    /// <summary>Transcribes normalized audio windows in speech order with episode-relative segment and available token timing.</summary>
    /// <param name="modelPath">Path to a multilingual Whisper model file.</param>
    /// <param name="audio">Audio windows in ascending sample order. Forward gaps are allowed.</param>
    /// <param name="cancellationToken">Cancels enumeration and requests cancellation of native processing.</param>
    /// <param name="gpuDevice">Vulkan device ordinal in Whisper, or null for the CPU.</param>
    /// <exception cref="InvalidDataException">The audio contains overlapping, out-of-order, or invalid sample windows.</exception>
    IAsyncEnumerable<TranscriptionSegment> TranscribeAsync(string modelPath, IAsyncEnumerable<PodcastAudioWindow> audio,
        CancellationToken cancellationToken = default, int? gpuDevice = null);
}
