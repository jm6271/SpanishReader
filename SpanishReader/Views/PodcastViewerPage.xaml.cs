using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.ViewModels;

namespace SpanishReader.Views;

public sealed partial class PodcastViewerPage : Page, INavigationAware
{
    private readonly DispatcherQueueTimer _timer;
    private bool _updatingSlider;

    public PodcastViewerViewModel ViewModel { get; }

    public PodcastViewerPage(PodcastViewerViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(80);
        _timer.Tick += (_, _) => ViewModel.RefreshPlayback();
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ViewModel.Position) or nameof(ViewModel.Duration))
                UpdateTimeline();
            if (args.PropertyName == nameof(ViewModel.CanPlay))
            {
                if (ViewModel.CanPlay)
                    _timer.Start();
                else
                    _timer.Stop();
            }
        };
    }

    public void OnNavigatedTo(object? parameter)
    {
        if (parameter is not long episodeId || episodeId <= 0)
            throw new ArgumentException("A podcast episode ID is required.", nameof(parameter));

        _ = ViewModel.LoadAsync(episodeId);
    }

    public void OnNavigatedFrom() => ViewModel.Deactivate();

    private void OnPageSizeChanged(object sender, SizeChangedEventArgs args) =>
        VisualStateManager.GoToState(this, args.NewSize.Width < 680 ? "Narrow" : "Wide", false);

    private void OnPlayPause(object sender, RoutedEventArgs args) => ViewModel.TogglePlayback();

    private void OnJumpBack(object sender, RoutedEventArgs args) => ViewModel.SeekBy(TimeSpan.FromSeconds(-10));

    private void OnJumpForward(object sender, RoutedEventArgs args) => ViewModel.SeekBy(TimeSpan.FromSeconds(10));

    private void OnSubtitleSelected(object sender, RoutedEventArgs args)
    {
        ViewModel.SelectSubtitle();
        if (string.IsNullOrEmpty(ViewModel.EnglishText))
            return;

        // On a short window the translation can start below the visible subtitle.
        // Measure the expanded notes before asking the scroll viewer to reveal them.
        UpdateLayout();
        TranslationSection.StartBringIntoView();
    }

    private void OnSeekChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (!_updatingSlider)
            ViewModel.Seek(TimeSpan.FromSeconds(args.NewValue));
    }

    private void UpdateTimeline()
    {
        // A clock update must not seek the player, including when Maximum coerces Value.
        _updatingSlider = true;
        try
        {
            SeekSlider.Maximum = ViewModel.Duration.TotalSeconds;
            SeekSlider.Value = ViewModel.Position.TotalSeconds;
        }
        finally
        {
            _updatingSlider = false;
        }

        ElapsedText.Text = FormatTime(ViewModel.Position);
        DurationText.Text = FormatTime(ViewModel.Duration);
    }

    private static string FormatTime(TimeSpan time) => time.TotalHours >= 1
        ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
        : $"{time.Minutes}:{time.Seconds:00}";
}
