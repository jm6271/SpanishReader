using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;
using SpanishReader.Core.ViewModels;

namespace SpanishReader.Core.Tests;

public sealed class PodcastViewerTests : IDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("podcast-viewer-tests-");
    private readonly TestPlayback _playback = new();
    private readonly SqliteStoryRepository _repository;
    private readonly PodcastAudioStorage _storage;
    private readonly PodcastViewerViewModel _viewer;

    public PodcastViewerTests()
    {
        _repository = new SqliteStoryRepository(Path.Combine(_data.FullName, "library.db"));
        _storage = new PodcastAudioStorage(_data.FullName, _repository);
        _viewer = new PodcastViewerViewModel(_repository, _storage, _playback, new TestNavigation());
    }

    [Fact]
    public async Task PlaybackAndSeeksUseTheEpisodeClockAndClearSubtitlesInGaps()
    {
        var episode = await AddEpisodeAsync();
        await _viewer.LoadAsync(episode.Id);
        Assert.Equal(_storage.GetAudioPath(episode.RelativeAudioPath), _playback.AudioPath);
        Assert.Equal(At(9), _viewer.Duration);
        Assert.Equal("", _viewer.SpanishText);
        _viewer.TogglePlayback();
        Assert.Equal("Pause", _viewer.PlayLabel);

        _playback.Position = At(1);
        _viewer.RefreshPlayback();
        Assert.Equal("Hola.", _viewer.SpanishText);
        _playback.Position = At(3);
        _viewer.RefreshPlayback();
        Assert.Equal("", _viewer.SpanishText);

        _viewer.Seek(At(6));
        Assert.Equal("Adiós.", _viewer.SpanishText);
        _viewer.Seek(At(1));
        Assert.Equal("Hola.", _viewer.SpanishText);
        _viewer.Seek(At(8));
        Assert.Equal("", _viewer.SpanishText);
    }

    [Fact]
    public async Task SelectionRewindsToTheDisplayedSentenceStartEvenIfPlaybackHasJustCrossedItsEnd()
    {
        var episode = await AddEpisodeAsync();
        await _viewer.LoadAsync(episode.Id);
        _viewer.TogglePlayback();
        _playback.Position = At(2.95);
        _viewer.RefreshPlayback();
        _playback.Position = At(3.01);
        _viewer.SelectSubtitle();
        Assert.False(_playback.IsPlaying);
        Assert.Equal(At(1), _viewer.Position);
        Assert.Equal("Hola.", _viewer.SpanishText);
        Assert.Equal("Hello.", _viewer.EnglishText);

        _viewer.TogglePlayback();
        Assert.True(_playback.IsPlaying);
        Assert.Equal(At(1), _playback.Position);
        Assert.Equal("", _viewer.EnglishText);
        Assert.Equal("Hola.", _viewer.SpanishText);

        _viewer.TogglePlayback();
        _viewer.Seek(At(6));
        _viewer.SelectSubtitle();
        Assert.Equal("Goodbye.", _viewer.EnglishText);
        Assert.Equal(At(6), _viewer.Position);
        _viewer.Seek(At(1));
        Assert.False(_playback.IsPlaying);
        Assert.Equal("Hola.", _viewer.SpanishText);
        Assert.Equal("", _viewer.EnglishText);
    }

    [Fact]
    public async Task SelectionRewindsAtMostThreeSecondsAndKeepsThePositionOnRepeatedClicks()
    {
        var episode = await _repository.AddEpisodeAsync("Podcast", $"podcasts/episode-{Guid.NewGuid():N}.wav",
            [new("Una frase más larga.", "A longer sentence.", At(1), At(8))]);
        await _viewer.LoadAsync(episode.Id);
        _viewer.Seek(At(7));
        _viewer.TogglePlayback();

        _viewer.SelectSubtitle();
        Assert.False(_playback.IsPlaying);
        Assert.Equal(At(4), _viewer.Position);
        Assert.Equal("A longer sentence.", _viewer.EnglishText);

        _viewer.SelectSubtitle();
        Assert.Equal(At(4), _viewer.Position);
        _viewer.TogglePlayback();
        Assert.True(_playback.IsPlaying);
        Assert.Equal(At(4), _playback.Position);
    }

    [Fact]
    public async Task LeavingCancelsAnIncompleteOpenAndASecondEpisodeStartsFresh()
    {
        var first = await AddEpisodeAsync();
        var second = await AddEpisodeAsync("Segundo");
        _playback.OpenGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var previousLoad = _viewer.LoadAsync(first.Id);
        await _playback.OpenStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        _viewer.Deactivate();
        Assert.Null(_playback.AudioPath);
        _playback.OpenGate = null;

        await _viewer.LoadAsync(second.Id);
        await previousLoad;
        Assert.Equal("Segundo", _viewer.Title);
        Assert.Equal(TimeSpan.Zero, _viewer.Position);
        Assert.Equal("", _viewer.EnglishText);
        Assert.True(_viewer.CanPlay);
        Assert.False(_viewer.IsLoading);
        Assert.Equal(_storage.GetAudioPath(second.RelativeAudioPath), _playback.AudioPath);

        _viewer.TogglePlayback();
        _viewer.Deactivate();
        Assert.Null(_playback.AudioPath);
        Assert.False(_playback.IsPlaying);
        Assert.False(_viewer.CanPlay);
    }

    [Fact]
    public async Task MissingAudioIsReportedAndLaterEpisodesCanStillPlay()
    {
        var episode = await AddEpisodeAsync();
        _playback.Failure = new FileNotFoundException();
        await _viewer.LoadAsync(episode.Id);
        Assert.Equal("The saved audio file is missing.", _viewer.Error);
        Assert.False(_viewer.CanPlay);
        Assert.Null(_playback.AudioPath);

        _playback.Failure = null;
        await _viewer.LoadAsync(episode.Id);
        Assert.Equal("", _viewer.Error);
        Assert.True(_viewer.CanPlay);
    }

    private Task<PodcastEpisodeSummary> AddEpisodeAsync(string title = "Primero") =>
        _repository.AddEpisodeAsync(title, $"podcasts/episode-{Guid.NewGuid():N}.wav",
            [new("Hola.", "Hello.", At(1), At(3)), new("Adiós.", "Goodbye.", At(5), At(8))]);

    private static TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);

    public void Dispose() => _data.Delete(recursive: true);

    private sealed class TestNavigation : INavigationService
    {
        public void Navigate<T>(object? parameter = null) where T : class { }
    }

    private sealed class TestPlayback : IPodcastPlayback
    {
        public string? AudioPath { get; private set; }
        public TimeSpan Duration => At(9);
        public TimeSpan Position { get; set; }
        public bool CanSeek => true;
        public bool IsPlaying { get; private set; }
        public Exception? Failure { get; set; }
        public TaskCompletionSource OpenStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource? OpenGate { get; set; }

        public async Task OpenAsync(string audioPath, CancellationToken cancellationToken)
        {
            AudioPath = audioPath;
            OpenStarted.TrySetResult();
            if (OpenGate is { } gate)
                await gate.Task.WaitAsync(cancellationToken);
            if (Failure is { } failure)
                throw failure;
        }

        public void Play() => IsPlaying = true;
        public void Pause() => IsPlaying = false;
        public void Seek(TimeSpan position) => Position = position;
        public void Close()
        {
            AudioPath = null;
            IsPlaying = false;
            Position = TimeSpan.Zero;
        }
    }
}
