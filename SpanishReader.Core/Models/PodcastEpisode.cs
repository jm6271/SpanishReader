namespace SpanishReader.Core.Models;

public sealed record PodcastEpisode(PodcastEpisodeSummary Summary, IReadOnlyList<PodcastSentence> Sentences);
