namespace SpanishReader.Core.Models;

/// <summary>A translated sentence with times relative to the start of the episode audio.</summary>
public sealed record PodcastSentence(string SpanishText, string EnglishText, TimeSpan Start, TimeSpan End);
