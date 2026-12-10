namespace SpanishReader.Core.Models;

public sealed record TranscriptionSegment(TimeSpan Start, TimeSpan End, string Text);
