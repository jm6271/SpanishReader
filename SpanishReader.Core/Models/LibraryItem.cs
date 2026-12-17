namespace SpanishReader.Core.Models;

public enum LibraryMediaType
{
    Story,
    Podcast
}

public sealed class LibraryItem
{
    public LibraryItem(Story story)
    {
        MediaType = LibraryMediaType.Story;
        Story = story;
    }

    public LibraryItem(PodcastEpisodeSummary podcast)
    {
        MediaType = LibraryMediaType.Podcast;
        Podcast = podcast;
    }

    public LibraryMediaType MediaType { get; }
    public Story? Story { get; }
    public PodcastEpisodeSummary? Podcast { get; }

    // Each constructor supplies exactly one source. Keep the original story object
    // for the reader and edit commands, and only the summary for a podcast.
    public long Id => Story?.Id ?? Podcast!.Id;
    public string Title => Story?.Title ?? Podcast!.Title;
    public string EnglishTitle => Story?.EnglishTitle ?? string.Empty;
    public string PodcastTitle => Podcast?.PodcastTitle ?? string.Empty;
    public string Author => Story?.Author ?? string.Empty;
    public DateTime DateAdded => Story?.DateAdded ?? Podcast!.DateAdded;
    public CEFR? Level => Story?.Level;
    public bool IsStory => MediaType == LibraryMediaType.Story;

    // Story and podcast IDs come from separate tables and can overlap.
    public (LibraryMediaType MediaType, long Id) Key => (MediaType, Id);
}
