using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;
using SpanishReader.Core.ViewModels;
using static SpanishReader.Core.Models.PodcastImportStage;

namespace SpanishReader.Core.Tests;

public sealed class PodcastImportTests : IDisposable
{
    private static readonly byte[] SourceBytes = [1, 2, 3, 4];
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(5);
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("podcast-import-tests-");
    private readonly HttpClient _client = new();
    private readonly SqliteStoryRepository _repository;
    private readonly PodcastAudioStorage _storage;
    private readonly WhisperModelService _models;
    private readonly TestDecoder _decoder = new();
    private readonly TestTranscriber _transcriber = new();
    private readonly TestTranslator _translator = new();
    private readonly PodcastImportService _import;

    private string SourcePath => Path.Combine(_data.FullName, "source.wav");
    private string LibraryPath => Path.Combine(_data.FullName, "library.db");

    public PodcastImportTests()
    {
        File.WriteAllBytes(SourcePath, SourceBytes);
        _repository = new SqliteStoryRepository(LibraryPath);
        _storage = new PodcastAudioStorage(_data.FullName, _repository);
        _models = new WhisperModelService(_client, _data.FullName);
        _import = new PodcastImportService(_models, _storage, _decoder, _transcriber, _translator);
    }

    [Fact]
    public async Task FailedGpuAttemptRestartsOnCpuAndKeepsTheNoticeAndPreference()
    {
        InstallModel(WhisperModelId.SmallQ5);
        var settings = new WhisperDeviceSettings(_data.FullName, () => new(
            [new(0, "intel", "Intel Graphics", false), new(1, "nvidia", "NVIDIA GeForce", true)]));
        var importer = new PodcastImportService(_models, _storage, _decoder, _transcriber, _translator, settings);
        settings.Save(settings.ReadOptions().Options.Single(option => option.Name == "Intel Graphics"));
        _transcriber.FailGpuAfterSegment = true;
        var progress = new ImportProgress();

        await importer.ImportAsync(SourcePath, "Episodio", progress);

        Assert.Equal(new int?[] { 0, null }, _transcriber.Devices);
        Assert.Equal(new[] { "Hola.", "Adiós." }, _translator.Inputs);
        Assert.Equal("Intel Graphics", settings.ReadOptions().Selected.Name);
        Assert.Contains(progress.Reports, item => item.Stage == Transcribing && item.TranscriptionDevice == "Intel Graphics");
        Assert.Contains(progress.Reports, item => item.Stage == Translating && item.TranscriptionNotice?.Contains("CPU") == true);
        Assert.Single(await _repository.GetEpisodeSummariesAsync());
    }

    [Fact]
    public async Task InaccessiblePickerSelectionClearsThePreviousAudioWhileDismissalKeepsIt()
    {
        InstallModel(WhisperModelId.SmallQ5);
        var picker = new TestAudioPicker { SelectedPath = SourcePath };
        var viewModel = new PodcastImportViewModel(_import, picker, new UnexpectedNavigation());
        await viewModel.ChooseAudioCommand.ExecuteAsync(null);
        viewModel.Title = "Mi podcast";

        picker.SelectedPath = null;
        await viewModel.ChooseAudioCommand.ExecuteAsync(null);
        Assert.Equal("source.wav", viewModel.AudioFileName);
        Assert.Equal("Mi podcast", viewModel.Title);
        Assert.Empty(viewModel.ErrorMessage);

        picker.SelectedPath = string.Empty;
        await viewModel.ChooseAudioCommand.ExecuteAsync(null);
        Assert.Contains("local copy", viewModel.ErrorMessage);
        Assert.Empty(viewModel.AudioFileName);
        Assert.Equal("Mi podcast", viewModel.Title);
        await viewModel.ImportCommand.ExecuteAsync(null);
        Assert.Null(_decoder.StagedPath);
        await AssertNothingSavedAsync();

        picker.SelectedPath = SourcePath;
        await viewModel.ChooseAudioCommand.ExecuteAsync(null);
        Assert.Equal("source.wav", viewModel.AudioFileName);
        Assert.Empty(viewModel.ErrorMessage);
    }

    [Fact]
    public async Task ImportsOrderedSentencePairsAndKeepsTheOriginalModelThroughSave()
    {
        string originalModel = InstallModel(WhisperModelId.SmallQ5);
        InstallModel(WhisperModelId.BaseQ5);
        _transcriber.DuringTranscription = async _ =>
        {
            Assert.Equal(originalModel, _transcriber.ModelPath);
            await _models.SelectAsync(WhisperModelId.BaseQ5);
            await Assert.ThrowsAsync<InvalidOperationException>(() => _models.DeleteAsync(WhisperModelId.SmallQ5));
        };
        using var cancellation = new CancellationTokenSource();
        var progress = new ImportProgress(value =>
        {
            if (value.Stage == Saving)
            {
                Assert.True(_models.IsInUse(WhisperModelId.SmallQ5));
                cancellation.Cancel();
            }
        });

        var saved = await _import.ImportAsync(SourcePath, "  Mi podcast  ", progress, cancellation.Token,
            podcastTitle: "  Voces en español  ");

        Assert.Equal("Mi podcast", saved.Title);
        Assert.Equal("Voces en español", saved.PodcastTitle);
        Assert.Equal(saved, Assert.Single(await _repository.GetEpisodeSummariesAsync()));
        var episode = Assert.IsType<PodcastEpisode>(await _repository.GetEpisodeAsync(saved.Id));
        // The last transcription ends after the decoded audio. Its saved end
        // must follow the normalized timeline, including the gap before window two.
        Assert.Equal(
            [new("Hola.", "Hello.", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)),
             new("Adiós.", "Goodbye.", TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5))],
            episode.Sentences);
        Assert.Equal(["Hola.", "Adiós."], _translator.Inputs);
        Assert.Equal(
            [new(CheckingModel), new(PreparingAudio), new(Transcribing, TranscriptionDevice: "CPU"), new(Translating, 0, 2),
             new(Translating, 1, 2), new(Translating, 2, 2), new(Saving)],
            progress.Reports);
        Assert.Contains(".part.", _decoder.StagedPath);
        Assert.False(File.Exists(_decoder.StagedPath));
        string audio = _storage.GetAudioPath(saved.RelativeAudioPath);
        Assert.Equal(audio, Assert.Single(ManagedAudio()));
        Assert.Equal(SourceBytes, File.ReadAllBytes(audio));
        Assert.Equal(SourceBytes, File.ReadAllBytes(SourcePath));
        Assert.Equal(WhisperModelId.BaseQ5, _models.SelectedModel);
        Assert.False(_models.IsInUse(WhisperModelId.SmallQ5));
    }

    [Fact]
    public async Task CancelsDuringTranscriptionAndAllowsRetryAfterCleanup()
    {
        InstallModel(WhisperModelId.SmallQ5);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _transcriber.DuringTranscription = async token =>
        {
            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        };
        using var cancellation = new CancellationTokenSource();
        var progress = new ImportProgress();
        var import = _import.ImportAsync(SourcePath, "Episodio", progress, cancellation.Token);
        try
        {
            await started.Task.WaitAsync(WaitLimit);
            Assert.True(File.Exists(_decoder.StagedPath));
            await Assert.ThrowsAsync<InvalidOperationException>(() => _import.ImportAsync(SourcePath, "Duplicado"));
        }
        finally { cancellation.Cancel(); }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => import.WaitAsync(WaitLimit));
        Assert.Equal([CheckingModel, PreparingAudio, Transcribing], progress.Reports.Select(value => value.Stage));
        Assert.Empty(_translator.Inputs);
        await AssertNothingSavedAsync();
        _transcriber.DuringTranscription = null;
        await VerifyRetryAsync();
    }

    [Theory]
    [InlineData("Hola.")]
    [InlineData("Adiós.")]
    public async Task WaitsForAnInFlightTranslationAndCancelsBeforeSave(string blockedSentence)
    {
        InstallModel(WhisperModelId.SmallQ5);
        var translating = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var translated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _translator.DuringTranslation = sentence =>
        {
            if (sentence != blockedSentence)
                return Task.CompletedTask;
            translating.SetResult();
            return translated.Task;
        };
        using var cancellation = new CancellationTokenSource();
        var progress = new ImportProgress();
        var import = _import.ImportAsync(SourcePath, "Episodio", progress, cancellation.Token);
        try
        {
            await translating.Task.WaitAsync(WaitLimit);
            cancellation.Cancel();
            Assert.False(import.IsCompleted);
            Assert.True(File.Exists(_decoder.StagedPath));
        }
        finally { translated.TrySetResult(); }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => import.WaitAsync(WaitLimit));
        Assert.Equal(blockedSentence, _translator.Inputs.Last());
        Assert.DoesNotContain(progress.Reports, value => value.Stage == Saving);
        await AssertNothingSavedAsync();
        _translator.DuringTranslation = null;
        await VerifyRetryAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingModelGivesSettingsGuidanceBeforeStaging(bool clearedSelection)
    {
        if (clearedSelection)
        {
            InstallModel(WhisperModelId.SmallQ5);
            await _models.DeleteAsync(WhisperModelId.SmallQ5);
        }

        var error = await Assert.ThrowsAsync<PodcastImportException>(() => _import.ImportAsync(SourcePath, "Episodio"));

        Assert.Equal(CheckingModel, error.Stage);
        Assert.Contains("Settings", error.Message);
        Assert.Null(_decoder.StagedPath);
        await AssertNothingSavedAsync();
        InstallModel(WhisperModelId.SmallQ5);
        await _models.SelectAsync(WhisperModelId.SmallQ5);
        await VerifyRetryAsync();
    }

    [Theory]
    [InlineData("missing.wav", "source file")]
    [InlineData("unsupported.ogg", "MP3, M4A, or WAV")]
    public async Task UnreadableOrUnsupportedSourceIsRejectedBeforeDecoding(string name, string guidance)
    {
        InstallModel(WhisperModelId.SmallQ5);
        string path = Path.Combine(_data.FullName, name);
        if (name.EndsWith(".ogg", StringComparison.Ordinal))
            File.Copy(SourcePath, path);

        var error = await Assert.ThrowsAsync<PodcastImportException>(() => _import.ImportAsync(path, "Episodio"));

        Assert.Equal(PreparingAudio, error.Stage);
        Assert.Contains(guidance, error.Message);
        Assert.Null(_decoder.StagedPath);
        await AssertNothingSavedAsync();
    }

    [Fact]
    public async Task CorruptAudioReportsPreparationFailureAndCleansUp()
    {
        InstallModel(WhisperModelId.SmallQ5);
        _decoder.Failure = new InvalidDataException("Unsupported encoding");

        var error = await Assert.ThrowsAsync<PodcastImportException>(() => _import.ImportAsync(SourcePath, "Episodio"));

        Assert.Equal(PreparingAudio, error.Stage);
        Assert.Contains("playable MP3, M4A, or WAV", error.Message);
        Assert.Same(_decoder.Failure, error.InnerException);
        await AssertNothingSavedAsync();
    }

    [Theory]
    [InlineData("")]
    [InlineData("[MÚSICA]")]
    [InlineData("...")]
    public async Task UnusableTranscriptFailsBeforeTranslation(string text)
    {
        InstallModel(WhisperModelId.SmallQ5);
        _transcriber.Segments = text.Length == 0 ? [] : [new(TimeSpan.Zero, TimeSpan.FromSeconds(2), text)];

        var error = await Assert.ThrowsAsync<PodcastImportException>(() => _import.ImportAsync(SourcePath, "Episodio"));

        Assert.Equal(Transcribing, error.Stage);
        Assert.Contains("Spanish speech", error.Message);
        Assert.Empty(_translator.Inputs);
        await AssertNothingSavedAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOrBlankTranslationLeavesNoPartialEpisode(bool throws)
    {
        InstallModel(WhisperModelId.SmallQ5);
        _translator.Translate = sentence => sentence == "Hola." ? "Hello." :
            throws ? throw new InvalidOperationException("Simulated translation failure") : " ";

        var error = await Assert.ThrowsAsync<PodcastImportException>(() => _import.ImportAsync(SourcePath, "Episodio"));

        Assert.Equal(Translating, error.Stage);
        Assert.Contains("translated", error.Message);
        Assert.Equal(["Hola.", "Adiós."], _translator.Inputs);
        await AssertNothingSavedAsync();
    }

    [Fact]
    public async Task FailedSaveRollsBackTranscriptAndReclaimsPublishedAudio()
    {
        InstallModel(WhisperModelId.SmallQ5);
        Assert.Empty(await _repository.GetEpisodeSummariesAsync());
        ExecuteSql("""
            CREATE TRIGGER RejectPodcastSentence BEFORE INSERT ON PodcastSentences
            WHEN NEW.Position = 1 BEGIN SELECT RAISE(ABORT, 'Simulated save failure'); END;
            """);

        var error = await Assert.ThrowsAsync<PodcastImportException>(() => _import.ImportAsync(SourcePath, "Episodio"));

        Assert.Equal(Saving, error.Stage);
        Assert.IsType<SqliteException>(error.InnerException);
        await AssertNothingSavedAsync();
        ExecuteSql("DROP TRIGGER RejectPodcastSentence;");
        await VerifyRetryAsync();
    }

    private async Task VerifyRetryAsync()
    {
        var episode = await _import.ImportAsync(SourcePath, "Episodio");
        Assert.Equal(episode, Assert.Single(await _repository.GetEpisodeSummariesAsync()));
        Assert.Equal(2L, ExecuteSql("SELECT COUNT(*) FROM PodcastSentences;"));
        Assert.Single(ManagedAudio());
    }

    private async Task AssertNothingSavedAsync()
    {
        Assert.Empty(await _repository.GetEpisodeSummariesAsync());
        Assert.Equal(0L, ExecuteSql("SELECT COUNT(*) FROM PodcastSentences;"));
        Assert.Empty(ManagedAudio());
        Assert.Equal(SourceBytes, File.ReadAllBytes(SourcePath));
        Assert.False(_models.IsInUse(WhisperModelId.SmallQ5));
    }

    private string[] ManagedAudio()
    {
        string directory = Path.Combine(_data.FullName, "podcasts");
        return Directory.Exists(directory) ? Directory.GetFiles(directory, "episode-*") : [];
    }

    private string InstallModel(WhisperModelId modelId)
    {
        // Controlled transcription needs an openable file. There is no model download.
        string folder = Path.Combine(_data.FullName, "Models", "Whisper");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, WhisperModelCatalog.Models.Single(model => model.Id == modelId).FileName);
        File.WriteAllBytes(path, [1]);
        return path;
    }

    private object? ExecuteSql(string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = LibraryPath, Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose()
    {
        _client.Dispose();
        _data.Delete(recursive: true);
    }

    private sealed class TestAudioPicker : IPodcastAudioPicker
    {
        public string? SelectedPath { get; set; }
        public Task<string?> PickAudioAsync() => Task.FromResult(SelectedPath);
    }

    private sealed class UnexpectedNavigation : INavigationService
    {
        public void Navigate<T>(object? parameter = null) where T : class =>
            throw new InvalidOperationException("The import form should stay open.");
    }

    private sealed class ImportProgress(Action<PodcastImportProgress>? onReport = null) : IProgress<PodcastImportProgress>
    {
        public List<PodcastImportProgress> Reports { get; } = [];
        public void Report(PodcastImportProgress value)
        {
            Reports.Add(value);
            onReport?.Invoke(value);
        }
    }

    private sealed class TestDecoder : IPodcastAudioDecoder
    {
        public string? StagedPath { get; private set; }
        public Exception? Failure { get; set; }

        public async IAsyncEnumerable<PodcastAudioWindow> DecodeAsync(string stagedAudioPath,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            StagedPath = stagedAudioPath;
            Assert.Equal(SourceBytes, await File.ReadAllBytesAsync(stagedAudioPath, cancellationToken));
            if (Failure is not null)
                throw Failure;
            var samples = new float[2 * PodcastAudioWindow.SampleRate];
            yield return new(0, samples);
            yield return new(3 * PodcastAudioWindow.SampleRate, samples);
        }
    }

    private sealed class TestTranscriber : ISpanishTranscriptionService
    {
        public string? ModelPath { get; private set; }
        public Func<CancellationToken, Task>? DuringTranscription { get; set; }
        public bool FailGpuAfterSegment { get; set; }
        public List<int?> Devices { get; } = [];
        public TranscriptionSegment[] Segments { get; set; } =
        [
            new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "Hola."),
            new(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(6), "Adiós.")
        ];

        public IAsyncEnumerable<TranscriptionSegment> TranscribeAsync(string modelPath, Stream normalizedWave,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async IAsyncEnumerable<TranscriptionSegment> TranscribeAsync(string modelPath,
            IAsyncEnumerable<PodcastAudioWindow> audio, [EnumeratorCancellation] CancellationToken cancellationToken = default,
            int? gpuDevice = null)
        {
            ModelPath = modelPath;
            Devices.Add(gpuDevice);
            await foreach (var window in audio.WithCancellation(cancellationToken))
            {
                if (window.StartSample == 0 && DuringTranscription is not null)
                    await DuringTranscription(cancellationToken);
            }
            if (gpuDevice.HasValue && FailGpuAfterSegment)
            {
                yield return new(TimeSpan.Zero, TimeSpan.FromSeconds(1), "Texto descartado.");
                throw new WhisperGpuException("Simulated Vulkan device loss.");
            }
            foreach (var segment in Segments)
                yield return segment;
        }
    }

    private sealed class TestTranslator : ITranslationService
    {
        public List<string> Inputs { get; } = [];
        public Func<string, Task>? DuringTranslation { get; set; }
        public Func<string, string> Translate { get; set; } = sentence => sentence == "Hola." ? " Hello. " : "Goodbye.";

        public async Task<string> TranslateAsync(string spanish, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Inputs.Add(spanish);
            // A running native translation ignores subsequent cancellation.
            if (DuringTranslation is not null)
                await DuringTranslation(spanish);
            return Translate(spanish);
        }
    }
}
