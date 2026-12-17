using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;
using SpanishReader.Core.ViewModels;

namespace SpanishReader.Core.Tests;

public sealed class LibraryIntegrationTests
{
    [Fact]
    public async Task FailedPodcastReadStillPublishesStoriesAndRetryUsesActiveCriteria()
    {
        var story = new Story { Id = 1, Title = "El bosque" };
        var stories = new LibraryQueryTests.Repository { Items = [story] };
        var podcasts = new LibraryTestSetup.PodcastRepository
        {
            Read = () => Task.FromException<IReadOnlyList<PodcastEpisodeSummary>>(new FormatException("Invalid podcast date"))
        };
        var navigation = new Navigation();
        var library = new MainPageViewModel(stories, podcasts, new PodcastAudioStorage(Path.GetTempPath(), podcasts), navigation);

        await library.LoadCommand.ExecuteAsync(null);

        Assert.Empty(library.ErrorMessage);
        Assert.Equal("Podcasts could not be loaded.", library.PodcastLoadErrorMessage);
        var storyItem = Assert.Single(library.Items);
        Assert.Same(story, storyItem.Story);
        Assert.True(library.OpenItemCommand.CanExecute(storyItem));
        library.OpenItemCommand.Execute(storyItem);
        Assert.Equal(typeof(ReadingPageViewModel), navigation.Target);
        Assert.Same(story, navigation.Parameter);

        library.SelectedMediaFilter = LibraryMediaFilter.Podcasts;
        library.SearchText = "bosque";
        Assert.Empty(library.Items);
        Assert.False(library.IsEmpty);
        Assert.False(library.HasNoResults);

        var episode = new PodcastEpisodeSummary(1, "Bosque de noche", "podcasts/test.wav", new DateTime(2026, 1, 1));
        var unrelated = episode with { Id = 2, Title = "Mar abierto" };
        podcasts.Read = () => Task.FromResult<IReadOnlyList<PodcastEpisodeSummary>>([episode, unrelated]);
        await library.LoadCommand.ExecuteAsync(null);

        Assert.Empty(library.PodcastLoadErrorMessage);
        Assert.Equal(episode, Assert.Single(library.Items).Podcast);
        library.SelectedMediaFilter = LibraryMediaFilter.All;
        Assert.Contains(library.Items, item => ReferenceEquals(item.Story, story));
    }

    [Fact]
    public async Task FailedStoryReadStillPublishesPodcastsAndRetryUsesActiveCriteria()
    {
        var stories = new LibraryQueryTests.Repository { Failure = new FormatException("Invalid story date") };
        var episode = new PodcastEpisodeSummary(1, "Bosque de noche", "podcasts/test.wav", new DateTime(2026, 1, 1));
        var podcasts = new LibraryTestSetup.PodcastRepository
        {
            Read = () => Task.FromResult<IReadOnlyList<PodcastEpisodeSummary>>([episode])
        };
        var navigation = new Navigation();
        var library = new MainPageViewModel(stories, podcasts, new PodcastAudioStorage(Path.GetTempPath(), podcasts), navigation)
        {
            SelectedMediaFilter = LibraryMediaFilter.Podcasts,
            SearchText = "bosque"
        };

        await library.LoadCommand.ExecuteAsync(null);

        Assert.Equal("Stories could not be loaded.", library.ErrorMessage);
        Assert.Empty(library.PodcastLoadErrorMessage);
        var podcastItem = Assert.Single(library.Items);
        Assert.Same(episode, podcastItem.Podcast);
        Assert.True(library.OpenItemCommand.CanExecute(podcastItem));
        library.OpenItemCommand.Execute(podcastItem);
        Assert.Equal(typeof(PodcastViewerViewModel), navigation.Target);
        Assert.Equal(episode.Id, navigation.Parameter);

        library.SelectedMediaFilter = LibraryMediaFilter.Stories;
        Assert.Empty(library.Items);
        Assert.False(library.IsEmpty);
        Assert.False(library.HasNoResults);

        var story = new Story { Id = 1, Title = "El bosque" };
        stories.Items = [story, new Story { Id = 2, Title = "Mar abierto" }];
        stories.Failure = null;
        await library.LoadCommand.ExecuteAsync(null);

        Assert.Empty(library.ErrorMessage);
        Assert.Same(story, Assert.Single(library.Items).Story);
        library.SelectedMediaFilter = LibraryMediaFilter.All;
        Assert.Contains(library.Items, item => ReferenceEquals(item.Podcast, episode));
    }

    [Fact]
    public async Task QueuedRefreshRereadsBothMediaWithTheCurrentQuery()
    {
        var previousRead = new TaskCompletionSource<IReadOnlyList<PodcastEpisodeSummary>>();
        var podcasts = new LibraryTestSetup.PodcastRepository();
        var matching = new PodcastEpisodeSummary(2, "Bosque al amanecer", "podcasts/test.wav", new DateTime(2026, 1, 1));
        var later = matching with { Id = 3, Title = "Bosque de noche", DateAdded = matching.DateAdded.AddDays(1) };
        var podcastReads = 0;
        podcasts.Read = () => ++podcastReads == 1 ? previousRead.Task : Task.FromResult<IReadOnlyList<PodcastEpisodeSummary>>([later, matching]);
        var stories = new LibraryQueryTests.Repository { Items = [new Story { Id = 2, Title = "Bosque" }] };
        var library = new MainPageViewModel(stories, podcasts, new PodcastAudioStorage(Path.GetTempPath(), podcasts), new Navigation());

        var load = library.LoadCommand.ExecuteAsync(null);
        library.SelectedSortOrder = LibrarySortOrder.OldestFirst;
        library.SelectedMediaFilter = LibraryMediaFilter.Podcasts;
        library.SearchText = "bosque";
        await library.LoadCommand.ExecuteAsync(null);
        previousRead.SetResult([matching with { Title = "Un episodio antiguo" }]);
        await load;

        Assert.Equal(2, stories.Loads);
        Assert.Equal(2, podcastReads);
        Assert.Equal(new[] { matching, later }, library.Items.Select(item => item.Podcast));
        Assert.False(library.HasNoResults);
        Assert.Equal(string.Empty, library.ErrorMessage);
    }

    [Fact]
    public async Task SameIdRoutesAndDeletesTheCorrectMediaAndPreservesTheAudioSource()
    {
        var directory = Directory.CreateTempSubdirectory("podcast-library-tests-");
        try
        {
            var repository = new SqliteStoryRepository(Path.Combine(directory.FullName, "library.db"));
            var storage = new PodcastAudioStorage(directory.FullName, repository);
            var navigation = new Navigation();
            var library = new MainPageViewModel(repository, repository, storage, navigation);
            var story = await repository.AddAsync(new Story
            {
                Title = "Una historia", Sentences = [new StorySentence { SpanishText = "Hola." }]
            });
            var source = Path.Combine(directory.FullName, "source.wav");
            await File.WriteAllTextAsync(source, "audio fixture");
            using var staged = await storage.StageAsync(source);
            var podcast = await staged.SaveAsync("Un episodio",
                [new PodcastSentence("Hola.", "Hello.", TimeSpan.Zero, TimeSpan.FromSeconds(1))]);
            var audioPath = storage.GetAudioPath(podcast.RelativeAudioPath);
            Assert.Equal(story.Id, podcast.Id);

            await library.LoadCommand.ExecuteAsync(null);
            var storyItem = Assert.Single(library.Items, item => item.IsStory);
            var podcastItem = Assert.Single(library.Items, item => !item.IsStory);
            library.OpenItemCommand.Execute(storyItem);
            Assert.Equal(typeof(ReadingPageViewModel), navigation.Target);
            Assert.Same(storyItem.Story, navigation.Parameter);
            library.OpenItemCommand.Execute(podcastItem);
            Assert.Equal(typeof(PodcastViewerViewModel), navigation.Target);
            Assert.Equal(podcast.Id, navigation.Parameter);

            await library.DeleteItemCommand.ExecuteAsync(storyItem);
            Assert.Equal(podcastItem.Key, Assert.Single(library.Items).Key);
            Assert.NotNull(await repository.GetEpisodeAsync(podcast.Id));
            Assert.True(File.Exists(audioPath));

            await library.DeleteItemCommand.ExecuteAsync(Assert.Single(library.Items));
            Assert.True(library.IsEmpty);
            Assert.Null(await repository.GetEpisodeAsync(podcast.Id));
            Assert.False(File.Exists(audioPath));
            Assert.Equal("audio fixture", await File.ReadAllTextAsync(source));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CommittedPodcastDeletionRefreshesLibraryWhenAudioIsLocked()
    {
        // Windows prevents deletion of a file opened without FileShare.Delete.
        if (!OperatingSystem.IsWindows()) return;

        var directory = Directory.CreateTempSubdirectory("podcast-library-tests-");
        try
        {
            var repository = new SqliteStoryRepository(Path.Combine(directory.FullName, "library.db"));
            var storage = new PodcastAudioStorage(directory.FullName, repository);
            var stories = new LibraryQueryTests.Repository();
            var library = new MainPageViewModel(stories, repository, storage, new Navigation());
            var source = Path.Combine(directory.FullName, "source.wav");
            await File.WriteAllTextAsync(source, "audio fixture");
            using var staged = await storage.StageAsync(source);
            var episode = await staged.SaveAsync("Un episodio",
                [new PodcastSentence("Hola.", "Hello.", TimeSpan.Zero, TimeSpan.FromSeconds(1))]);
            var audioPath = storage.GetAudioPath(episode.RelativeAudioPath);
            await library.LoadCommand.ExecuteAsync(null);

            var story = new Story { Id = episode.Id, Title = "Una historia" };
            stories.Items = [story];
            using (File.OpenRead(audioPath))
            {
                await library.DeleteItemCommand.ExecuteAsync(Assert.Single(library.Items));

                Assert.Null(await repository.GetEpisodeAsync(episode.Id));
                Assert.True(File.Exists(audioPath));
                Assert.Same(story, Assert.Single(library.Items).Story);
                Assert.Empty(library.ActionErrorMessage);
                Assert.Contains("Deleted “Un episodio”", library.ActionWarningMessage);
                Assert.Contains("retry audio cleanup", library.ActionWarningMessage);
                Assert.False(library.IsDeleting);
            }

            await storage.CleanupAsync();
            Assert.False(File.Exists(audioPath));
            Assert.True(File.Exists(source));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class Navigation : INavigationService
    {
        public Type? Target { get; private set; }
        public object? Parameter { get; private set; }

        public void Navigate<T>(object? parameter = null) where T : class
        {
            Target = typeof(T);
            Parameter = parameter;
        }
    }
}

internal static class LibraryTestSetup
{
    public static MainPageViewModel CreateStoryLibrary(IStoryRepository repository, INavigationService navigation)
    {
        var podcasts = new PodcastRepository();
        return new MainPageViewModel(repository, podcasts, new PodcastAudioStorage(Path.GetTempPath(), podcasts), navigation);
    }

    internal sealed class PodcastRepository : IPodcastRepository
    {
        public Func<Task<IReadOnlyList<PodcastEpisodeSummary>>> Read { get; set; } =
            () => Task.FromResult<IReadOnlyList<PodcastEpisodeSummary>>([]);

        public Task<IReadOnlyList<PodcastEpisodeSummary>> GetEpisodeSummariesAsync() => Read();
        public Task<PodcastEpisodeSummary> AddEpisodeAsync(string title, string relativeAudioPath,
            IReadOnlyList<PodcastSentence> sentences, string? podcastTitle = null) => throw new NotSupportedException();
        public Task<PodcastEpisodeSummary?> UpdateEpisodeTitlesAsync(long episodeId, string title, string? podcastTitle) =>
            throw new NotSupportedException();
        public Task<PodcastEpisode?> GetEpisodeAsync(long episodeId) => throw new NotSupportedException();
        public Task DeleteEpisodeAsync(long episodeId) => throw new NotSupportedException();
    }
}
