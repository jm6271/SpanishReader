using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Services;
using SpanishReader.Core.ViewModels;
using SpanishReader.Services;
using SpanishReader.Views;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace SpanishReader
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : Application
    {
        private bool _closing;

        public IServiceProvider Services { get; }

        /// <summary>
        /// The main application window. Use <c>App.Window</c> from any class that needs
        /// the window reference (for dialogs, pickers, interop, etc.).
        /// </summary>
        public static Window Window { get; private set; } = null!;

        /// <summary>
        /// The UI thread dispatcher. Use <c>App.DispatcherQueue</c> to marshal calls
        /// to the UI thread. Fully qualified to avoid CS0104 ambiguity with
        /// <see cref="Windows.System.DispatcherQueue"/>.
        /// </summary>
        public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

        /// <summary>
        /// The native window handle (HWND). Use for file pickers,
        /// <c>DataTransferManager</c>, and any WinRT interop that requires
        /// <c>InitializeWithWindow</c>.
        /// </summary>
        public static nint WindowHandle =>
            WinRT.Interop.WindowNative.GetWindowHandle(Window);

        /// <summary>
        /// Initializes the singleton application object.
        /// </summary>
        public App()
        {
            InitializeComponent();

            var services = new ServiceCollection();
            services.AddSingleton(_ => new ThemePreferenceStore(
                Path.Combine(Path.GetDirectoryName(AppDataPath.GetDatabasePath())!, "theme.txt")));
            services.AddSingleton(_ => new WindowPlacementStore(
                Path.Combine(Path.GetDirectoryName(AppDataPath.GetDatabasePath())!, "window-placement.json")));
            services.AddSingleton(_ => new SqliteStoryRepository(
                AppDataPath.GetDatabasePath(), Path.Combine(AppContext.BaseDirectory, "BundledStories")));
            services.AddSingleton<IStoryRepository>(sp => sp.GetRequiredService<SqliteStoryRepository>());
            services.AddSingleton<IPodcastRepository>(sp => sp.GetRequiredService<SqliteStoryRepository>());
            services.AddSingleton(sp => new PodcastAudioStorage(Path.GetDirectoryName(AppDataPath.GetDatabasePath())!,
                sp.GetRequiredService<IPodcastRepository>()));
            services.AddSingleton<IPodcastAudioDecoder, MediaFoundationPodcastAudioDecoder>();
            services.AddSingleton<ISpanishTranscriptionService, WhisperTranscriptionService>();
            services.AddSingleton(_ => new WhisperDeviceSettings(Path.GetDirectoryName(AppDataPath.GetDatabasePath())!));
            services.AddSingleton<ITranslationService>(_ => new BergamotTranslationService(
                Path.Combine(AppContext.BaseDirectory, "TranslationModels", "esen", "config.yml")));
            services.AddSingleton<MainPageViewModel>();
            services.AddSingleton(_ => new ModelDownloadService(new HttpClient(),
                Path.Combine(Path.GetDirectoryName(AppDataPath.GetDatabasePath())!, "Models", ModelDownloadService.FileName)));
            services.AddSingleton<HttpClient>();
            services.AddSingleton(sp => new WhisperModelService(sp.GetRequiredService<HttpClient>(),
                Path.GetDirectoryName(AppDataPath.GetDatabasePath())!));
            services.AddSingleton<PodcastImportService>();
            services.AddSingleton<IPodcastAudioPicker, PodcastAudioPicker>();
            services.AddSingleton<PodcastImportViewModel>();
            services.AddSingleton<WhisperSettingsViewModel>();
            services.AddSingleton<LlamaSharpLLMService>();
            services.AddSingleton<ILLMService>(sp => sp.GetRequiredService<LlamaSharpLLMService>());
            services.AddSingleton<MainPage>();
            services.AddSingleton(_ => new KokoroSpeechSynthesizer(
                Path.Combine(Path.GetDirectoryName(AppDataPath.GetDatabasePath())!, "Models", KokoroSpeechSynthesizer.ModelFileName),
                Path.Combine(AppContext.BaseDirectory, "voices")));
            services.AddSingleton(sp =>
            {
                var speechModel = new ModelDownloadService(new HttpClient(),
                    Path.Combine(Path.GetDirectoryName(AppDataPath.GetDatabasePath())!, "Models", KokoroSpeechSynthesizer.ModelFileName),
                    KokoroSpeechSynthesizer.ModelSha256, downloadUrl: KokoroSpeechSynthesizer.ModelUrl);
                var synthesizer = sp.GetRequiredService<KokoroSpeechSynthesizer>();
                return new ModelDownloadViewModel(speechModel,
                    path => path is null ? synthesizer.ReleaseModelAsync() : Task.CompletedTask);
            });
            services.AddSingleton(sp => new SettingsPageViewModel(sp.GetRequiredService<INavigationService>(),
                new(sp.GetRequiredService<ModelDownloadService>(), sp.GetRequiredService<LlamaSharpLLMService>().SetModelPathAsync),
                sp.GetRequiredService<ModelDownloadViewModel>(), sp.GetRequiredService<ReadAloudViewModel>(),
                sp.GetRequiredService<WhisperSettingsViewModel>()));
            services.AddSingleton<SettingsPage>();
            services.AddSingleton<MainWindow>();
            services.AddSingleton<ImportPage>();
            services.AddSingleton<ImportPageViewModel>();
            services.AddSingleton<EditStoryPage>();
            services.AddSingleton<EditStoryPageViewModel>();
            services.AddSingleton<WindowsReadAloudService>();
            services.AddSingleton<KokoroReadAloudService>();
            services.AddSingleton(_ => new ReadAloudPreferenceStore(Path.Combine(Path.GetDirectoryName(AppDataPath.GetDatabasePath())!, "speech.json")));
            services.AddSingleton(sp => new ReadAloudViewModel(sp.GetRequiredService<WindowsReadAloudService>(),
                sp.GetRequiredService<KokoroReadAloudService>(), sp.GetRequiredService<ReadAloudPreferenceStore>()));
            services.AddSingleton<ReadingPage>();
            services.AddSingleton<ReadingPageViewModel>();
            services.AddSingleton<IPodcastPlayback, PodcastPlayback>();
            services.AddSingleton<PodcastViewerViewModel>();
            services.AddSingleton<PodcastViewerPage>();

            services.AddSingleton<NavigationService>();
            services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());

            Services = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true
            });
        }

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
#if ENABLE_WHISPER_SMOKE_TEST
            var commandLine = Environment.GetCommandLineArgs();
            if (commandLine.Length > 1 && commandLine[1] == "--verify-whisper")
            {
                // Run before opening a window or resolving services that use app data.
                Environment.Exit(Task.Run(() => Verification.WhisperSmokeTest.RunAsync(commandLine[2..]))
                    .GetAwaiter().GetResult());
                return;
            }
            if (commandLine.Length > 1 && commandLine[1] == "--verify-podcast-audio")
            {
                Environment.Exit(Task.Run(() => Verification.PodcastAudioSmokeTest.RunAsync(commandLine[2..],
                    Services.GetRequiredService<IPodcastAudioDecoder>(),
                    Services.GetRequiredService<ISpanishTranscriptionService>())).GetAwaiter().GetResult());
                return;
            }
#endif
#if ENABLE_PODCAST_VIEWER_VERIFICATION
            var viewerCommandLine = Environment.GetCommandLineArgs();
            bool verifyViewer = viewerCommandLine.Length > 1 && viewerCommandLine[1] == "--verify-podcast-viewer";
            if (verifyViewer && (viewerCommandLine.Length != 3 ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SPANISHREADER_PODCAST_TEST_PROFILE"))))
                throw new ArgumentException("Specify a fixture directory and set SPANISHREADER_PODCAST_TEST_PROFILE.");
#endif
            DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            // Resolve eagerly so the app has one LLM service throughout its lifetime.
            var downloader = Services.GetRequiredService<ModelDownloadService>();
            var llm = Services.GetRequiredService<LlamaSharpLLMService>();
            if (downloader.IsInstalled)
                llm.SetModelPathAsync(downloader.ModelPath).GetAwaiter().GetResult();
            Window = Services.GetRequiredService<MainWindow>();
            WindowPlacementService.Restore(Window, Services.GetRequiredService<WindowPlacementStore>());
            Window.AppWindow.Closing += OnWindowClosing;
            Window.Closed += OnWindowClosed;
#if ENABLE_PODCAST_VIEWER_VERIFICATION
            if (verifyViewer)
                Verification.PodcastViewerVerification.Open(Window, Services, viewerCommandLine[2]);
#endif
            Window.Activate();

            var podcastAudio = Services.GetRequiredService<PodcastAudioStorage>();
            // Recovery is best-effort on launch. A storage problem should leave the
            // story library usable and can be retried on a later launch or delete.
            _ = Task.Run(async () =>
            {
                try { await podcastAudio.CleanupAsync().ConfigureAwait(false); }
                catch (Exception exception)
                {
                    System.Diagnostics.Trace.TraceWarning("Podcast audio recovery failed: {0}", exception);
                }
            });
        }

        private async void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
        {
            // Defer the system close so the dispatcher can keep running while the
            // LLM cancels native work and releases its model.
            args.Cancel = true;
            if (_closing) return;
            _closing = true;
            try
            {
                var llm = Services.GetRequiredService<LlamaSharpLLMService>();
                // Let the system close event return even if the model is already idle.
                await Task.Run(llm.Dispose).ConfigureAwait(
                    ConfigureAwaitOptions.ForceYielding | ConfigureAwaitOptions.ContinueOnCapturedContext);
            }
            finally
            {
                if (_closing)
                    Window.Close();
            }
        }

        private void OnWindowClosed(object sender, WindowEventArgs args)
        {
            _closing = false;
            Window.AppWindow.Closing -= OnWindowClosing;
            Window.Closed -= OnWindowClosed;
            // Capture before disposing services. This also handles Window.Close(),
            // which does not raise AppWindow.Closing like the system close button.
            WindowPlacementService.Save(Window, Services.GetRequiredService<WindowPlacementStore>());
            (Services as IDisposable)?.Dispose();
        }
    }
}
