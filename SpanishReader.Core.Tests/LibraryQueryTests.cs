using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;
using SpanishReader.Core.ViewModels;

namespace SpanishReader.Core.Tests;

public class LibraryQueryTests
{
    private static Story Story(long id, CEFR level = CEFR.A1, int day = 1) =>
        new() { Id = id, Title = $"Título {id}", Level = level, DateAdded = new DateTime(2026, 1, day) };

    private static LibraryItem Podcast(long id, string title, int day) =>
        new(new PodcastEpisodeSummary(id, title, $"podcasts/{id}.mp3", new DateTime(2026, 1, day)));

    private static readonly LibraryItem[] MixedItems =
    [
        Podcast(1, "Bosque de noche", 2),
        new(Story(2, CEFR.A1)),
        Podcast(3, "Mar abierto", 3),
        new(Story(1, CEFR.B1, 2))
    ];

    [Theory]
    [InlineData(LibraryMediaFilter.All, "Podcast:3,Story:1,Podcast:1,Story:2")]
    [InlineData(LibraryMediaFilter.Stories, "Story:1,Story:2")]
    [InlineData(LibraryMediaFilter.Podcasts, "Podcast:3,Podcast:1")]
    public void FiltersMixedMediaAndKeepsBothItemsWithTheSameId(LibraryMediaFilter filter, string expected)
    {
        var result = LibraryQuery.Apply(MixedItems, mediaFilter: filter);

        Assert.Equal(expected, Keys(result));
        Assert.False(result.IsEmpty);
        Assert.False(result.HasNoResults);
    }

    [Theory]
    [InlineData(LibrarySortOrder.NewestFirst, "Podcast:3,Story:1,Podcast:1,Story:2")]
    [InlineData(LibrarySortOrder.OldestFirst, "Story:2,Story:1,Podcast:1,Podcast:3")]
    [InlineData(LibrarySortOrder.CefrAscending, "Story:2,Story:1,Podcast:3,Podcast:1")]
    [InlineData(LibrarySortOrder.CefrDescending, "Story:1,Story:2,Podcast:3,Podcast:1")]
    public void SortsMixedMediaWithDeterministicTiesAndUngradedPodcastsLastInCefrOrder(
        LibrarySortOrder sortOrder, string expected)
    {
        Assert.Equal(expected, Keys(LibraryQuery.Apply(MixedItems, sortOrder)));
        Assert.Equal(expected, Keys(LibraryQuery.Apply(MixedItems.Reverse().ToArray(), sortOrder)));
    }

    [Fact]
    public void CombinesTitleSearchWithMediaAndLevelFilters()
    {
        var story = new LibraryItem(new Story
        {
            Id = 1, Title = "El paseo", EnglishTitle = "Forest walk", Author = "Ana", Level = CEFR.B1
        });
        var podcast = Podcast(1, "Bosque de noche", 2);
        LibraryItem[] items = [story, podcast];

        Assert.Same(podcast, Assert.Single(LibraryQuery.Apply(items, searchText: "  bOSQUE  ").Items));
        Assert.True(LibraryQuery.Apply(items, searchText: "bosque", mediaFilter: LibraryMediaFilter.Stories).HasNoResults);
        Assert.Same(story, Assert.Single(LibraryQuery.Apply(items, searchText: "forest").Items));
        Assert.Same(story, Assert.Single(LibraryQuery.Apply(items, searchText: "ana").Items));
        Assert.True(LibraryQuery.Apply(items, searchText: "1.mp3").HasNoResults);
        Assert.Same(story, Assert.Single(LibraryQuery.Apply(items, level: CEFR.B1).Items));
        Assert.True(LibraryQuery.Apply(items, level: CEFR.B1, mediaFilter: LibraryMediaFilter.Podcasts).HasNoResults);
        Assert.Same(podcast, Assert.Single(LibraryQuery.Apply(items, mediaFilter: LibraryMediaFilter.Podcasts).Items));
    }

    [Fact]
    public void FindsEpisodesByPodcastTitleWhenEpisodeTitleDoesNotMatch()
    {
        var episode = new LibraryItem(new PodcastEpisodeSummary(
            4, "El viaje", "podcasts/4.mp3", new DateTime(2026, 1, 4), "Voces en español"));

        var result = LibraryQuery.Apply([.. MixedItems, episode], searchText: "  vOCES  ");

        Assert.Same(episode, Assert.Single(result.Items));
    }

    [Fact]
    public void DistinguishesAnEmptyLibraryFromAQueryWithoutMatches()
    {
        var empty = LibraryQuery.Apply([], searchText: "podcast");
        Assert.Empty(empty.Items);
        Assert.True(empty.IsEmpty);
        Assert.False(empty.HasNoResults);

        var noResults = LibraryQuery.Apply(MixedItems, searchText: "sin coincidencias");
        Assert.Empty(noResults.Items);
        Assert.False(noResults.IsEmpty);
        Assert.True(noResults.HasNoResults);
    }

    private static string Keys(LibraryQueryResult result) =>
        string.Join(",", result.Items.Select(item => $"{item.Key.MediaType}:{item.Key.Id}"));

    [Theory]
    [InlineData(LibrarySortOrder.NewestFirst, "4,3,2,1")]
    [InlineData(LibrarySortOrder.OldestFirst, "1,2,3,4")]
    [InlineData(LibrarySortOrder.CefrAscending, "3,2,4,1")]
    [InlineData(LibrarySortOrder.CefrDescending, "4,1,3,2")]
    public async Task SortsWithDeterministicTies(LibrarySortOrder sort, string expected)
    {
        var repository = new Repository { Items = [Story(1, CEFR.C2), Story(3, CEFR.A1, 2), Story(2), Story(4, CEFR.C2, 2)] };
        var vm = LibraryTestSetup.CreateStoryLibrary(repository, new Navigation());
        await vm.LoadCommand.ExecuteAsync(null);
        vm.SelectedSortOrder = sort;
        Assert.Equal(expected, string.Join(",", vm.Items.Select(s => s.Id)));
        Assert.Equal(1, repository.Loads);
    }

    [Fact]
    public async Task EveryLevelAndAllLevelsRestoreOriginalObjectsAndCollection()
    {
        var repository = new Repository { Items = Enum.GetValues<CEFR>().Select((level, i) => Story(i + 1, level)).ToArray() };
        var vm = LibraryTestSetup.CreateStoryLibrary(repository, new Navigation());
        var collection = vm.Items;
        await vm.LoadCommand.ExecuteAsync(null);
        foreach (var level in Enum.GetValues<CEFR>())
        {
            vm.SelectedLevel = level;
            Assert.Same(repository.Items.Single(s => s.Level == level), Assert.Single(vm.Items).Story);
        }
        vm.SelectedLevel = null;
        Assert.Equal(6, vm.Items.Count);
        Assert.Same(collection, vm.Items);
        Assert.Equal(1, repository.Loads);
    }

    [Fact]
    public async Task MetadataSearchCombinesWithLevelAndClearsWithoutReloading()
    {
        var a = Story(1); a.Title = "Árbol";
        var b = Story(2, CEFR.B1); b.EnglishTitle = "Forest";
        var c = Story(3); c.Author = "FOREST";
        var vm = LibraryTestSetup.CreateStoryLibrary(new Repository { Items = [a, b, c] }, new Navigation());
        await vm.LoadCommand.ExecuteAsync(null);
        vm.SearchText = "  forest  ";
        Assert.Equal(new long[] { 3, 2 }, vm.Items.Select(s => s.Id));
        vm.SelectedLevel = CEFR.A1;
        Assert.Same(c, Assert.Single(vm.Items).Story);
        vm.SearchText = "árBOL";
        Assert.Same(a, Assert.Single(vm.Items).Story);
        vm.SearchText = "arbol";
        Assert.True(vm.HasNoResults);
        Assert.False(vm.IsEmpty);
        vm.SearchText = " \t ";
        Assert.Equal(2, vm.Items.Count);
        vm.SelectedLevel = null;
        Assert.Equal(3, vm.Items.Count);
    }

    [Fact]
    public async Task PendingLoadUsesLatestCriteriaAndSuppressesEmptyFeedback()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<Story>>();
        var vm = LibraryTestSetup.CreateStoryLibrary(new Repository { Pending = pending.Task }, new Navigation());
        var load = vm.LoadCommand.ExecuteAsync(null);
        vm.SelectedLevel = CEFR.B1;
        vm.SearchText = "Título";
        vm.SelectedSortOrder = LibrarySortOrder.OldestFirst;
        Assert.False(vm.IsEmpty);
        Assert.False(vm.HasNoResults);
        pending.SetResult([Story(1), Story(2, CEFR.B1), Story(3, CEFR.B1, 2)]);
        await load;
        Assert.Equal(new long[] { 2, 3 }, vm.Items.Select(s => s.Id));
    }

    [Fact]
    public async Task RefreshEditDeleteAndRetryKeepCriteriaAndCorrectEmptyStates()
    {
        var story = Story(1, CEFR.B1);
        var repository = new Repository { Items = [story] };
        var vm = LibraryTestSetup.CreateStoryLibrary(repository, new Navigation());
        vm.SelectedLevel = CEFR.B1;
        vm.SearchText = "Título";
        vm.SelectedSortOrder = LibrarySortOrder.OldestFirst;
        await vm.LoadCommand.ExecuteAsync(null);
        // Returning from an edit can move a story outside the active filter.
        story.Level = CEFR.C2;
        vm.PrepareForDisplay(new LibraryChange(story, LibraryChangeKind.Updated));
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.HasNoResults);
        var imported = Story(2, CEFR.B1);
        repository.Items = [story, imported];
        vm.PrepareForDisplay(imported);
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.Same(imported, Assert.Single(vm.Items).Story);
        await vm.DeleteItemCommand.ExecuteAsync(new LibraryItem(imported));
        Assert.True(vm.HasNoResults);
        repository.Failure = new IOException();
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.False(vm.HasNoResults);
        Assert.False(vm.IsEmpty);
        repository.Failure = null;
        repository.Items = [];
        await vm.LoadCommand.ExecuteAsync(null);
        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasNoResults);
        Assert.Equal(CEFR.B1, vm.SelectedLevel);
        Assert.Equal("Título", vm.SearchText);
        Assert.Equal(LibrarySortOrder.OldestFirst, vm.SelectedSortOrder);
    }

    internal sealed class Repository : IStoryRepository
    {
        public IReadOnlyList<Story> Items { get; set; } = [];
        public Task<IReadOnlyList<Story>>? Pending { get; set; }
        public Exception? Failure { get; set; }
        public int Loads { get; private set; }
        public Task<IReadOnlyList<Story>> GetAllAsync()
        {
            Loads++;
            return Failure is not null ? Task.FromException<IReadOnlyList<Story>>(Failure) : Pending ?? Task.FromResult(Items);
        }
        public Task DeleteAsync(long id) { Items = Items.Where(s => s.Id != id).ToArray(); return Task.CompletedTask; }
        public Task<Story> AddAsync(Story story) => throw new NotSupportedException();
        public Task<Story> UpdateAsync(Story story) => throw new NotSupportedException();
        public Task UpdateSentenceTranslationAsync(long storyId, long sentenceId, string text) => throw new NotSupportedException();
    }
    private sealed class Navigation : INavigationService
    {
        public void Navigate<T>(object? parameter = null) where T : class { }
    }
}

