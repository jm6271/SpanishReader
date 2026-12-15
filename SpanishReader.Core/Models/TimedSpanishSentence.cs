namespace SpanishReader.Core.Models;

/// <summary>A Spanish sentence with an inclusive start and exclusive end on the episode timeline.</summary>
public sealed record TimedSpanishSentence(string Text, TimeSpan Start, TimeSpan End)
{
    public bool Contains(TimeSpan position) => position >= Start && position < End;
}
