namespace SpanishReader.Core.Models;

public sealed record PodcastEpisodeSummary(long Id, string Title, string RelativeAudioPath, DateTime DateAdded,
    string? PodcastTitle = null);
