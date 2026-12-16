using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpanishReader.Core.Abstractions;

namespace SpanishReader.Core.ViewModels;

public partial class SettingsPageViewModel(
    INavigationService navigationService, ModelDownloadViewModel languageModel,
    ModelDownloadViewModel readAloudModel, ReadAloudViewModel readAloud,
    WhisperSettingsViewModel whisper) : ObservableObject
{
    private PodcastImportViewModel? _podcastImport;

    public ModelDownloadViewModel LanguageModel { get; } = languageModel;
    public ModelDownloadViewModel ReadAloudModel { get; } = readAloudModel;
    public ReadAloudViewModel ReadAloud { get; } = readAloud;
    public WhisperSettingsViewModel Whisper { get; } = whisper;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BackLabel), nameof(BackDescription), nameof(BackAutomationId))]
    public partial bool ReturnsToImport { get; private set; }

    public string BackLabel => ReturnsToImport ? "Import" : "Library";
    public string BackDescription => ReturnsToImport ? "Back to import" : "Back to library";
    public string BackAutomationId => ReturnsToImport ? "BackToImport" : "BackToLibrary";

    public void PrepareForDisplay(object? parameter)
    {
        _podcastImport = parameter as PodcastImportViewModel;
        ReturnsToImport = _podcastImport is not null;
    }

    [RelayCommand]
    private void Back()
    {
        if (_podcastImport is not null)
            navigationService.Navigate<ImportPageViewModel>(_podcastImport);
        else
            navigationService.Navigate<MainPageViewModel>();
    }
}
