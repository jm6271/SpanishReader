using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;

namespace SpanishReader.Core.ViewModels;

public partial class PodcastViewerViewModel(IPodcastRepository repository, PodcastAudioStorage storage,
    IPodcastPlayback playback, INavigationService navigation) : ObservableObject
{
    private CancellationTokenSource? _load;
    private IReadOnlyList<PodcastSentence> _sentences = [];
    private PodcastSentence? _currentSentence;

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _canPlay;
    [ObservableProperty] private bool _canSeek;
    [ObservableProperty] private string _playLabel = "Play";
    [ObservableProperty] private TimeSpan _position;
    [ObservableProperty] private TimeSpan _duration;
    [ObservableProperty] private string _spanishText = "";
    [ObservableProperty] private string _englishText = "";
    [ObservableProperty] private string _error = "";

    public async Task LoadAsync(long episodeId)
    {
        Deactivate();
        using var load = new CancellationTokenSource();
        _load = load;
        IsLoading = true;
        try
        {
            var episode = await repository.GetEpisodeAsync(episodeId);
            // A repository read already in progress can finish after leaving the page.
            if (load.IsCancellationRequested)
                return;
            if (episode is null)
            {
                Error = "This podcast episode is no longer available.";
                return;
            }

            Title = episode.Summary.Title;
            _sentences = episode.Sentences;
            await playback.OpenAsync(storage.GetAudioPath(episode.Summary.RelativeAudioPath), load.Token);
            if (load.IsCancellationRequested)
                return;

            Duration = playback.Duration;
            CanSeek = playback.CanSeek;
            CanPlay = true;
            RefreshPlayback();
        }
        catch (Exception exception)
        {
            if (!load.IsCancellationRequested)
                ShowPlaybackError(exception);
        }
        finally
        {
            if (ReferenceEquals(_load, load))
            {
                _load = null;
                IsLoading = false;
            }
        }
    }

    public void RefreshPlayback()
    {
        if (!CanPlay)
            return;
        if (playback.Failure is { } failure)
        {
            ShowPlaybackError(failure);
            return;
        }

        PlayLabel = playback.IsPlaying ? "Pause" : "Play";
        UpdatePosition(playback.Position);
    }

    public void TogglePlayback()
    {
        if (!CanPlay)
            return;
        if (playback.IsPlaying)
            playback.Pause();
        else
        {
            EnglishText = "";
            playback.Play();
        }
        RefreshPlayback();
    }

    public void SeekBy(TimeSpan offset) => Seek(playback.Position + offset);

    public void Seek(TimeSpan position)
    {
        if (!CanSeek)
            return;

        position = BoundPosition(position);
        EnglishText = "";
        playback.Seek(position);
        // Show the requested subtitle immediately while the decoder completes the seek.
        UpdatePosition(position);
    }

    public void SelectSubtitle()
    {
        if (!CanPlay || _currentSentence is not { } selected)
            return;

        // Capture the displayed sentence before pausing. The player may be a few
        // milliseconds further along than the most recent subtitle refresh.
        bool wasPlaying = playback.IsPlaying;
        playback.Pause();
        if (wasPlaying && CanSeek)
        {
            var position = BoundPosition(playback.Position);
            var threeSecondsBack = position - TimeSpan.FromSeconds(3);
            var target = selected.Start > threeSecondsBack ? selected.Start : threeSecondsBack;
            if (target < position)
                playback.Seek(target);
        }

        EnglishText = selected.EnglishText;
        RefreshPlayback();
    }

    public void Deactivate()
    {
        _load?.Cancel();
        _load = null;
        ResetPlayback();
        IsLoading = false;
        Title = Error = "";
    }

    [RelayCommand]
    private void Back() => navigation.Navigate<MainPageViewModel>();

    private TimeSpan BoundPosition(TimeSpan position) => TimeSpan.FromTicks(Math.Clamp(position.Ticks, 0, Duration.Ticks));

    private void UpdatePosition(TimeSpan position)
    {
        Position = BoundPosition(position);
        // Keep the activated subtitle visible until Play or a seek clears its translation.
        if (EnglishText.Length > 0)
            return;

        _currentSentence = _sentences.FirstOrDefault(sentence => Position >= sentence.Start && Position < sentence.End);
        SpanishText = _currentSentence?.SpanishText ?? "";
    }

    private void ShowPlaybackError(Exception exception)
    {
        Trace.TraceWarning("Podcast playback failed: {0}", exception);
        ResetPlayback();
        Error = exception is FileNotFoundException or DirectoryNotFoundException
            ? "The saved audio file is missing."
            : "The saved podcast audio could not be played.";
    }

    private void ResetPlayback()
    {
        playback.Close();
        CanPlay = CanSeek = false;
        PlayLabel = "Play";
        Position = Duration = TimeSpan.Zero;
        _sentences = [];
        _currentSentence = null;
        SpanishText = EnglishText = "";
    }
}
