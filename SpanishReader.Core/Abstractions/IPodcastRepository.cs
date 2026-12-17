using SpanishReader.Core.Models;

namespace SpanishReader.Core.Abstractions;

public interface IPodcastRepository
{
    /// <summary>Saves an episode and its complete translated transcript atomically, in collection order.</summary>
    Task<PodcastEpisodeSummary> AddEpisodeAsync(
        string title, string relativeAudioPath, IReadOnlyList<PodcastSentence> sentences, string? podcastTitle = null);

    /// <summary>Updates the two titles and returns the saved metadata, or null if the episode is absent.</summary>
    Task<PodcastEpisodeSummary?> UpdateEpisodeTitlesAsync(long episodeId, string title, string? podcastTitle);

    /// <summary>Loads episode metadata newest first without reading transcripts.</summary>
    Task<IReadOnlyList<PodcastEpisodeSummary>> GetEpisodeSummariesAsync();

    /// <summary>Loads one episode with its ordered transcript, or returns null if it is absent.</summary>
    Task<PodcastEpisode?> GetEpisodeAsync(long episodeId);

    /// <summary>Removes the episode and transcript together. An absent episode is already deleted.</summary>
    Task DeleteEpisodeAsync(long episodeId);
}
