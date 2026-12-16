using SpanishReader.Core.Models;

namespace SpanishReader.Core.Services;

/// <summary>An import failure with a stage and a message suitable for the Import page.</summary>
public sealed class PodcastImportException(PodcastImportStage stage, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public PodcastImportStage Stage { get; } = stage;
}
