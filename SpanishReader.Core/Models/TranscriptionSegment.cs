namespace SpanishReader.Core.Models;

/// <summary>A transcription segment with timestamps relative to the episode audio.</summary>
public sealed record TranscriptionSegment(TimeSpan Start, TimeSpan End, string Text)
{
    public IReadOnlyList<TranscriptionTextTiming> TextTimings { get; init; } = [];
}
