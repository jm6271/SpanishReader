namespace SpanishReader.Core.Models;

/// <summary>Episode-relative timing for a UTF-16 slice of a transcription segment's text.</summary>
public readonly record struct TranscriptionTextTiming(int Offset, int Length, TimeSpan Start, TimeSpan End);
