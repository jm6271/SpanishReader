using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;
using SpanishReader.Core.Models;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Services;

namespace SpanishReader.Core.ViewModels;

public partial class MainPageViewModel(IStoryRepository storyRepository, IPodcastRepository podcastRepository,
    PodcastAudioStorage podcastStorage, INavigationService navigationService) : ObservableObject
{
    private bool _reloadRequested;
    // Keep the unfiltered snapshot so changing criteria can restore hidden items.
    private readonly List<LibraryItem> _allItems = [];
    private LibraryQueryResult _libraryResult = new([], 0);

    [ObservableProperty] public partial LibrarySortOrder SelectedSortOrder { get; set; } = LibrarySortOrder.NewestFirst;
    [ObservableProperty] public partial CEFR? SelectedLevel { get; set; }
    [ObservableProperty] public partial LibraryMediaFilter SelectedMediaFilter { get; set; } = LibraryMediaFilter.All;
    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;

    partial void OnSelectedSortOrderChanged(LibrarySortOrder value) => RefreshVisibleItems();
    partial void OnSelectedLevelChanged(CEFR? value) => RefreshVisibleItems();
    partial void OnSelectedMediaFilterChanged(LibraryMediaFilter value) => RefreshVisibleItems();
    partial void OnSearchTextChanged(string value) => RefreshVisibleItems();
    public ObservableCollection<LibraryItem> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(HasNoResults))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(HasNoResults))]
    public partial string ErrorMessage { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    [NotifyPropertyChangedFor(nameof(HasNoResults))]
    public partial string PodcastLoadErrorMessage { get; set; } = string.Empty;

    [ObservableProperty] public partial string SuccessMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial string ImportWarningMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial string ActionWarningMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial string ActionErrorMessage { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseLibrary))]
    [NotifyCanExecuteChangedFor(nameof(EditStoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteItemCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenItemCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportStoryCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenSettingsCommand))]
    public partial bool IsDeleting { get; set; }

    public bool CanUseLibrary => !IsDeleting;
    public bool IsEmpty => CanShowEmptyState && _libraryResult.IsEmpty;
    public bool HasNoResults => CanShowEmptyState && _libraryResult.HasNoResults;
    private bool CanShowEmptyState => !IsLoading && ErrorMessage.Length == 0 && PodcastLoadErrorMessage.Length == 0;

    private void RefreshVisibleItems()
    {
        _libraryResult = LibraryQuery.Apply(_allItems, SelectedSortOrder, SelectedLevel, SearchText, SelectedMediaFilter);
        Items.Clear();
        foreach (var item in _libraryResult.Items) Items.Add(item);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasNoResults));
    }

    // Navigation can deliver a saved item before this singleton page loads.
    public void PrepareForDisplay(object? parameter)
    {
        SuccessMessage = ImportWarningMessage = ActionWarningMessage = ActionErrorMessage = string.Empty;
        if (parameter is PodcastEpisodeSummary podcast)
        {
            SuccessMessage = $"Imported “{podcast.Title}”.";
            return;
        }
        // Accept a bare Story for existing navigation callers as an import.
        var change = parameter as LibraryChange;
        var story = change?.Story ?? parameter as Story;
        if (story is null) return;
        var verb = change?.Kind == LibraryChangeKind.Updated ? "Updated" : "Imported";
        var missing = story.Sentences.Count(sentence => string.IsNullOrWhiteSpace(sentence.EnglishText));
        if (missing == 0)
            SuccessMessage = $"{verb} “{story.Title}”.";
        else
            ImportWarningMessage = $"{verb} “{story.Title}”. " +
                (missing == 1 ? "1 sentence has no English translation." : $"{missing} sentences have no English translation.");
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task LoadAsync()
    {
        // Navigation or deletion can request a refresh while an earlier read is pending.
        // Read both types again before publishing a snapshot if that happens.
        if (IsLoading)
        {
            _reloadRequested = true;
            return;
        }
        IsLoading = true;
        try
        {
            do
            {
                _reloadRequested = false;
                ErrorMessage = PodcastLoadErrorMessage = string.Empty;

                // The two reads can fail independently even when they share a database.
                IReadOnlyList<Story> stories = [];
                string storyError = string.Empty;
                try
                {
                    stories = await storyRepository.GetAllAsync();
                }
                catch (Exception)
                {
                    storyError = "Stories could not be loaded.";
                }

                IReadOnlyList<PodcastEpisodeSummary> podcasts = [];
                string podcastError = string.Empty;
                try
                {
                    podcasts = await podcastRepository.GetEpisodeSummariesAsync();
                }
                catch (Exception)
                {
                    podcastError = "Podcasts could not be loaded.";
                }

                if (_reloadRequested) continue;

                _allItems.Clear();
                _allItems.AddRange(stories.Select(story => new LibraryItem(story)));
                _allItems.AddRange(podcasts.Select(podcast => new LibraryItem(podcast)));
                ErrorMessage = storyError;
                PodcastLoadErrorMessage = podcastError;
                RefreshVisibleItems();
            } while (_reloadRequested);
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseLibrary))]
    private void ImportStory() => navigationService.Navigate<ImportPageViewModel>();

    [RelayCommand(CanExecute = nameof(CanUseLibrary))]
    private void OpenSettings() => navigationService.Navigate<SettingsPageViewModel>();

    [RelayCommand(CanExecute = nameof(CanUseLibrary))]
    private void OpenItem(LibraryItem? item)
    {
        if (item?.Story is { } story)
            navigationService.Navigate<ReadingPageViewModel>(story);
        else if (item?.Podcast is { } podcast)
            navigationService.Navigate<PodcastViewerViewModel>(podcast.Id);
    }

    [RelayCommand(CanExecute = nameof(CanUseLibrary))]
    private void EditStory(Story? story)
    {
        if (story is not null) navigationService.Navigate<EditStoryPageViewModel>(story);
    }

    public async Task<string> SavePodcastTitlesAsync(long episodeId, string title, string? podcastTitle)
    {
        if (string.IsNullOrWhiteSpace(title)) return "Enter an episode title.";

        PodcastEpisodeSummary? saved;
        try
        {
            saved = await podcastRepository.UpdateEpisodeTitlesAsync(episodeId, title, podcastTitle);
        }
        catch (Exception)
        {
            return "The episode could not be updated. Please try again.";
        }

        if (saved is null) return "This episode no longer exists in your library.";

        // A read that started before the edit may contain the old titles. Request
        // a fresh snapshot in that case and update the current list immediately.
        if (IsLoading) _reloadRequested = true;
        var updatedItem = new LibraryItem(saved);
        var index = _allItems.FindIndex(item => item.Key == updatedItem.Key);
        if (index >= 0)
        {
            _allItems[index] = updatedItem;
            RefreshVisibleItems();
        }
        ImportWarningMessage = ActionWarningMessage = ActionErrorMessage = string.Empty;
        SuccessMessage = $"Updated “{saved.Title}”.";
        return string.Empty;
    }

    // The WinUI page asks for confirmation before executing this command.
    [RelayCommand(CanExecute = nameof(CanUseLibrary))]
    private async Task DeleteItemAsync(LibraryItem? item)
    {
        if (item is null || IsDeleting) return;
        IsDeleting = true;
        SuccessMessage = ImportWarningMessage = ActionWarningMessage = ActionErrorMessage = string.Empty;
        try
        {
            if (item.MediaType == LibraryMediaType.Story)
                await storyRepository.DeleteAsync(item.Id);
            else
                await podcastStorage.DeleteEpisodeAsync(item.Id);

            SuccessMessage = $"Deleted “{item.Title}”.";
            await RemoveDeletedItemAsync(item);
        }
        catch (PodcastAudioCleanupException)
        {
            ActionWarningMessage = $"Deleted “{item.Title}”. The app will retry audio cleanup the next time it starts.";
            await RemoveDeletedItemAsync(item);
        }
        catch (Exception)
        {
            ActionErrorMessage = $"“{item.Title}” could not be deleted. Please try Delete again.";
            if (item.Podcast is not null)
                await LoadAsync();
        }
        finally
        {
            IsDeleting = false;
        }
    }

    private async Task RemoveDeletedItemAsync(LibraryItem item)
    {
        // Remove the committed deletion immediately, even if the refresh needs
        // to wait for an older read or the repository is temporarily unavailable.
        _allItems.RemoveAll(candidate => candidate.Key == item.Key);
        RefreshVisibleItems();
        await LoadAsync();
    }
}
