using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.ViewModels;

namespace SpanishReader.Views
{
    /// <summary>
    /// The main content page displayed inside the application window.
    /// </summary>
    public sealed partial class MainPage : Page, INavigationAware
    {
        private bool _dialogOpen;
        public MainPageViewModel ViewModel { get; }

        public MainPage(MainPageViewModel viewModel)
        {
            ViewModel = viewModel;
            InitializeComponent();
            DataContext = ViewModel;
            Loaded += OnLoaded;
        }

        private async void OnLoaded(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            await ViewModel.LoadCommand.ExecuteAsync(null);
        }

        public void OnNavigatedTo(object? parameter)
        {
            ViewModel.PrepareForDisplay(parameter);
        }

        private void OnItemClicked(object sender, ItemClickEventArgs e) =>
            ViewModel.OpenItemCommand.Execute(e.ClickedItem as LibraryItem);

        private void OnItemContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs e)
        {
            // Name the focusable row itself, including when the list reuses its container.
            if (!e.InRecycleQueue && e.Item is LibraryItem item)
                AutomationProperties.SetName(e.ItemContainer, $"{item.Title}, {item.MediaType}");
        }

        public static bool IsSortSelected(LibrarySortOrder selected, string value) => selected.ToString() == value;
        public static bool IsLevelSelected(CEFR? selected, string value) => (selected?.ToString() ?? "All") == value;
        public static bool IsMediaSelected(LibraryMediaFilter selected, string value) => selected.ToString() == value;

        private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                ViewModel.SearchText = sender.Text;
        }

        private void OnSortClicked(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            if (sender is RadioMenuFlyoutItem { Tag: string value } && Enum.TryParse<LibrarySortOrder>(value, out var sort))
                ViewModel.SelectedSortOrder = sort;
        }

        private void OnLevelClicked(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            if (sender is RadioMenuFlyoutItem { Tag: string value })
                ViewModel.SelectedLevel = value == "All" ? null : Enum.Parse<CEFR>(value);
        }

        private void OnMediaClicked(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            if (sender is RadioMenuFlyoutItem { Tag: string value } && Enum.TryParse<LibraryMediaFilter>(value, out var filter))
                ViewModel.SelectedMediaFilter = filter;
        }

        public static string ItemActionsName(string title) => $"Actions for {title}";

        private void OnEditStoryClicked(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            if (sender is MenuFlyoutItem { Tag: Story story } && ViewModel.EditStoryCommand.CanExecute(story))
                ViewModel.EditStoryCommand.Execute(story);
        }

        private async void OnDeleteItemClicked(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        {
            if (_dialogOpen || !ViewModel.CanUseLibrary || sender is not MenuFlyoutItem { Tag: LibraryItem item }) return;
            _dialogOpen = true;
            try
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = ActualTheme,
                    Title = item.IsStory ? "Delete story?" : "Delete podcast?",
                    Content = item.IsStory
                        ? $"“{item.Title}” and all its translations will be permanently deleted from your library."
                        : $"“{item.Title}”, its transcript and translations, and the library’s audio copy will be permanently deleted.",
                    PrimaryButtonText = "Delete",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                    await ViewModel.DeleteItemCommand.ExecuteAsync(item);
            }
            finally
            {
                _dialogOpen = false;
            }
        }

        // Use the same breakpoint as the reader; the CommandBar handles
        // moving commands to overflow when the remaining width is limited.
        private void OnPageSizeChanged(object sender, Microsoft.UI.Xaml.SizeChangedEventArgs e) =>
            Microsoft.UI.Xaml.VisualStateManager.GoToState(this, ActualWidth < 900 ? "Narrow" : "Wide", false);
    }
}
