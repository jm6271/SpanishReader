using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.ViewModels;

namespace SpanishReader.Views;

public sealed partial class SettingsPage : Page, INavigationAware
{
    public SettingsPageViewModel ViewModel { get; }
    public ModelDownloadViewModel LanguageModel => ViewModel.LanguageModel;
    public ModelDownloadViewModel ReadAloudModel => ViewModel.ReadAloudModel;
    public ReadAloudViewModel ReadAloud => ViewModel.ReadAloud;
    public WhisperSettingsViewModel Whisper => ViewModel.Whisper;

    public SettingsPage(SettingsPageViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    public void OnNavigatedTo(object? parameter) => ViewModel.PrepareForDisplay(parameter);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ReturnsToImport)
            WhisperHeading.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
        await Whisper.RefreshAsync();
    }

    private async void OnDeleteClicked(object sender, RoutedEventArgs e) =>
        await ConfirmDeleteAsync(ViewModel.LanguageModel.CanDelete, ViewModel.LanguageModel.DeleteCommand, "Delete language model?");

    private async void OnDeleteReadAloudClicked(object sender, RoutedEventArgs e) =>
        await ConfirmDeleteAsync(ViewModel.ReadAloudModel.CanDelete, ViewModel.ReadAloudModel.DeleteCommand, "Delete read-aloud model?");

    private async void OnDeleteWhisperClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WhisperModelViewModel model })
        {
            if (model.HasPartialDownload && !model.IsInstalled)
                await ConfirmDeleteAsync(model.CanDelete, model.DeleteCommand, $"Discard {model.Name} download?",
                    "The incomplete download will be removed. Downloading again will start from the beginning.");
            else
                await ConfirmDeleteAsync(model.CanDelete, model.DeleteCommand, $"Delete {model.Name}?");
        }
    }

    private async Task ConfirmDeleteAsync(bool canDelete, IAsyncRelayCommand deleteCommand, string title,
        string message = "The downloaded model will be removed from this device.")
    {
        if (!canDelete) return;
        var answer = await new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = message,
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        }.ShowAsync();
        if (answer == ContentDialogResult.Primary)
            await deleteCommand.ExecuteAsync(null);
    }
}
