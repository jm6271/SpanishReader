using SpanishReader.Core.Models;

namespace SpanishReader.Core.Abstractions;

public interface IPodcastAudioDecoder
{
    /// <summary>Reads staged podcast audio as contiguous windows of mono 16 kHz samples for Whisper.</summary>
    /// <remarks>Consume each window before advancing or disposing the enumerator. The decoder can reuse its buffer.</remarks>
    IAsyncEnumerable<PodcastAudioWindow> DecodeAsync(string stagedAudioPath,
        CancellationToken cancellationToken = default);
}
