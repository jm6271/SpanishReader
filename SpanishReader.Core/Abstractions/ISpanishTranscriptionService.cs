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
}
