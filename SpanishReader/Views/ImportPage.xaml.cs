using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.ViewModels;

namespace SpanishReader.Views;

public sealed partial class ImportPage : Page, INavigationAware
{
    public ImportPageViewModel ViewModel { get; }
    public PodcastImportViewModel Podcast { get; }

    public ImportPage(ImportPageViewModel viewModel, PodcastImportViewModel podcast)
    {
        ViewModel = viewModel;
        Podcast = podcast;
        InitializeComponent();
    }

    public void OnNavigatedTo(object? parameter)
    {
        bool returningFromSettings = ReferenceEquals(parameter, Podcast);
        if (returningFromSettings) Podcast.ResumeFromSettings();
        (returningFromSettings ? PodcastChoice : StoryChoice).IsChecked = true;
    }

    public bool CanChangeType(bool canEditStory, bool canEditPodcast) => canEditStory && canEditPodcast;

    private void OnImportTypeChanged(object sender, RoutedEventArgs args)
    {
        bool isPodcast = (RadioButton)sender == PodcastChoice;
        ImportHeading.Text = isPodcast ? "Import podcast" : "Import story";
        StoryInstructions.Visibility = StoryFeedback.Visibility = StoryForm.Visibility = StoryActions.Visibility =
            UiHelpers.WhenNot(isPodcast);
        PodcastFeedback.Visibility = PodcastForm.Visibility = PodcastActions.Visibility = UiHelpers.When(isPodcast);
        UpdateLayoutStates();
    }

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs e) => UpdateLayoutStates();

    private void UpdateLayoutStates()
    {
        bool narrow = ActualWidth < 900;
        bool shortPodcast = ActualHeight < 440 && PodcastForm?.Visibility == Visibility.Visible;
        VisualStateManager.GoToState(this, narrow ? "Narrow" : "Wide", false);
        VisualStateManager.GoToState(this, shortPodcast ? "ShortPodcast" : narrow ? "NarrowLayout" : "RegularLayout", false);
    }
}
