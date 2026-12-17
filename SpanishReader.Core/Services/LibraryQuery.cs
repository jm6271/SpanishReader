using SpanishReader.Core.Models;

namespace SpanishReader.Core.Services;

public sealed record LibraryQueryResult(IReadOnlyList<LibraryItem> Items, int TotalCount)
{
    public bool IsEmpty => TotalCount == 0;
    public bool HasNoResults => TotalCount > 0 && Items.Count == 0;
}

public static class LibraryQuery
{
    public static LibraryQueryResult Apply(
        IReadOnlyCollection<LibraryItem> items,
        LibrarySortOrder sortOrder = LibrarySortOrder.NewestFirst,
        CEFR? level = null,
        string searchText = "",
        LibraryMediaFilter mediaFilter = LibraryMediaFilter.All)
    {
        var query = searchText.Trim();
        var matches = items.Where(item => MatchesMedia(item, mediaFilter) &&
            (level is null || item.Level == level) && MatchesSearch(item, query));

        // For either CEFR direction, put ungraded items last and use newest
        // first within each level, including among podcasts.
        var ordered = sortOrder switch
        {
            LibrarySortOrder.OldestFirst => matches.OrderBy(item => item.DateAdded).ThenBy(item => item.Id),
            LibrarySortOrder.CefrAscending => matches.OrderBy(item => item.Level is null).ThenBy(item => item.Level)
                .ThenByDescending(item => item.DateAdded).ThenByDescending(item => item.Id),
            LibrarySortOrder.CefrDescending => matches.OrderBy(item => item.Level is null).ThenByDescending(item => item.Level)
                .ThenByDescending(item => item.DateAdded).ThenByDescending(item => item.Id),
            _ => matches.OrderByDescending(item => item.DateAdded).ThenByDescending(item => item.Id)
        };

        // The media type breaks date and ID ties between the two tables.
        return new(ordered.ThenBy(item => item.MediaType).ToArray(), items.Count);
    }

    private static bool MatchesMedia(LibraryItem item, LibraryMediaFilter filter) => filter switch
    {
        LibraryMediaFilter.Stories => item.MediaType == LibraryMediaType.Story,
        LibraryMediaFilter.Podcasts => item.MediaType == LibraryMediaType.Podcast,
        _ => true
    };

    private static bool MatchesSearch(LibraryItem item, string query) =>
        query.Length == 0 || item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.PodcastTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        (item.Story is { } story &&
         (story.EnglishTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
          story.Author.Contains(query, StringComparison.OrdinalIgnoreCase)));
}
