using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;

namespace SpanishReader.Core.ViewModels;

public partial class PodcastImportViewModel(PodcastImportService importer, IPodcastAudioPicker picker,
    INavigationService navigation) : ObservableObject
{
    private string? _sourcePath;
    private CancellationTokenSource? _cancellation;

    [ObservableProperty] public partial string AudioFileName { get; private set; } = string.Empty;
    [ObservableProperty] public partial string Title { get; set; } = string.Empty;
    [ObservableProperty] public partial string PodcastTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string ErrorMessage { get; private set; } = string.Empty;
    [ObservableProperty] public partial bool NeedsModel { get; private set; }
    [ObservableProperty] public partial bool WasCancelled { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    [NotifyCanExecuteChangedFor(nameof(ChooseAudioCommand), nameof(ImportCommand), nameof(OpenSettingsCommand))]
    public partial bool IsPicking { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsImporting), nameof(CanEdit), nameof(ProgressText),
        nameof(IsProgressIndeterminate), nameof(ProgressPercent), nameof(TranscriptionNotice))]
    [NotifyCanExecuteChangedFor(nameof(ChooseAudioCommand), nameof(ImportCommand), nameof(OpenSettingsCommand),
        nameof(CancelImportCommand))]
    public partial PodcastImportProgress? Progress { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText), nameof(IsProgressIndeterminate))]
    [NotifyCanExecuteChangedFor(nameof(CancelImportCommand))]
    public partial bool IsCancelling { get; private set; }

    public bool IsImporting => Progress.HasValue;
    public string TranscriptionNotice => Progress?.TranscriptionNotice ?? string.Empty;
    public bool CanEdit => !IsImporting && !IsPicking;
    private bool CanCancel => IsImporting && !IsCancelling && Progress?.Stage != PodcastImportStage.Saving;

    public bool IsProgressIndeterminate => IsCancelling || Progress?.TotalSentences is not > 0;
    public double ProgressPercent => Progress is { CompletedSentences: int completed, TotalSentences: > 0 } progress
        ? 100.0 * completed / progress.TotalSentences.Value : 0;

    public string ProgressText => Progress?.Stage switch
    {
        PodcastImportStage.Saving => "Saving podcast…",
        _ when IsCancelling => "Cancelling import…",
        PodcastImportStage.CheckingModel => "Checking the Whisper model…",
        PodcastImportStage.PreparingAudio => "Preparing audio…",
        PodcastImportStage.Transcribing when Progress?.TranscriptionDevice is string device =>
            $"Transcribing Spanish audio on {device}…",
        PodcastImportStage.Transcribing => "Transcribing Spanish audio…",
        PodcastImportStage.Translating => $"Translating sentences… {Progress.Value.CompletedSentences} of {Progress.Value.TotalSentences}",
        _ => string.Empty
    };

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ChooseAudioAsync()
    {
        if (!CanEdit) return;
        IsPicking = true;
        try
        {
            string? selected = await picker.PickAudioAsync();
            // Dismissing the picker or selecting the same file keeps the edited title.
            if (selected is null || selected == _sourcePath) return;
            ClearFeedback();
            if (string.IsNullOrWhiteSpace(selected))
            {
                // The replacement was selected, so the previous file must no longer be importable.
                _sourcePath = null;
                AudioFileName = string.Empty;
                ErrorMessage = "The selected audio is inaccessible. Download it to this device and choose the local copy, or choose another local file.";
                return;
            }

            _sourcePath = selected;
            AudioFileName = Path.GetFileName(selected);
            Title = Path.GetFileNameWithoutExtension(selected);
        }
        catch (Exception)
        {
            NeedsModel = WasCancelled = false;
            ErrorMessage = "The audio picker could not be opened. Try choosing the file again.";
        }
        finally { IsPicking = false; }
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task ImportAsync()
    {
        // Command execution can be requested programmatically while an earlier job is active.
        if (!CanEdit) return;
        ClearFeedback();
        if (string.IsNullOrEmpty(_sourcePath) || string.IsNullOrWhiteSpace(Title))
        {
            ErrorMessage = string.IsNullOrEmpty(_sourcePath)
                ? "Choose a local MP3, M4A, or WAV file." : "Enter an episode title.";
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        Progress = new(PodcastImportStage.CheckingModel);
        // Progress posts to the UI context. Ignore any queued updates once this attempt ends.
        var updates = new Progress<PodcastImportProgress>(update =>
        {
            if (_cancellation == cancellation) Progress = update;
        });
        PodcastEpisodeSummary saved;
        try
        {
            saved = await importer.ImportAsync(_sourcePath, Title, updates, cancellation.Token, PodcastTitle);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            WasCancelled = true;
            return;
        }
        catch (PodcastImportException exception)
        {
            ErrorMessage = exception.Message;
            NeedsModel = exception.Stage == PodcastImportStage.CheckingModel;
            return;
        }
        catch (InvalidOperationException exception)
        {
            ErrorMessage = exception.Message;
            return;
        }
        finally
        {
            _cancellation = null;
            IsCancelling = false;
            Progress = null;
        }

        // Clear the committed draft before navigating, even if the Library reload fails.
        _sourcePath = null;
        AudioFileName = Title = PodcastTitle = string.Empty;
        navigation.Navigate<MainPageViewModel>(saved);
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void CancelImport()
    {
        if (!CanCancel) return;
        IsCancelling = true;
        _cancellation?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void OpenSettings()
    {
        if (CanEdit) navigation.Navigate<SettingsPageViewModel>(this);
    }

    public void ResumeFromSettings()
    {
        if (NeedsModel) ClearFeedback();
    }

    private void ClearFeedback()
    {
        NeedsModel = WasCancelled = false;
        ErrorMessage = string.Empty;
    }
}
