using Microsoft.Data.Sqlite;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;

namespace SpanishReader.Core.Tests;

public sealed class PodcastAudioStorageTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SpanishReader.Tests", Guid.NewGuid().ToString("N"));
    private string AppDataDirectory => Path.Combine(_directory, "app-data");
    private string PodcastDirectory => Path.Combine(AppDataDirectory, "podcasts");
    private string DatabasePath => Path.Combine(AppDataDirectory, "SpanishReader.db");

    private static readonly PodcastSentence[] Transcript =
    [
        new("Hola, señor.", "Hello, sir.", TimeSpan.Zero, TimeSpan.FromSeconds(1)),
        new("Hasta luego.", "See you later.", TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4))
    ];

    [Theory]
    [InlineData(".MP3")]
    [InlineData(".m4a")]
    [InlineData(".wav")]
    public async Task ReopenedEpisodeUsesItsOwnAudioAfterMovingTheSource(string extension)
    {
        string source = CreateSource(extension);
        byte[] expected = File.ReadAllBytes(source);
        var repository = new SqliteStoryRepository(DatabasePath);
        var storage = new PodcastAudioStorage(AppDataDirectory, repository);
        using var staged = await storage.StageAsync(source);
        Assert.Equal(extension.ToLowerInvariant(), Path.GetExtension(staged.AudioPath));
        Assert.Equal(expected, File.ReadAllBytes(staged.AudioPath));
        Assert.Empty(await repository.GetEpisodeSummariesAsync());

        var summary = await staged.SaveAsync("Mi episodio", Transcript);
        Assert.False(File.Exists(staged.AudioPath));
        string movedSource = source + ".moved";
        File.Move(source, movedSource);

        var reopened = new SqliteStoryRepository(DatabasePath);
        var reopenedStorage = new PodcastAudioStorage(AppDataDirectory, reopened);
        await reopenedStorage.CleanupAsync();
        var episode = Assert.IsType<PodcastEpisode>(await reopened.GetEpisodeAsync(summary.Id));
        Assert.StartsWith("podcasts/", episode.Summary.RelativeAudioPath);
        Assert.Equal(Transcript, episode.Sentences);
        Assert.Equal(expected, File.ReadAllBytes(reopenedStorage.GetAudioPath(episode.Summary.RelativeAudioPath)));
        Assert.Equal(expected, File.ReadAllBytes(movedSource));
    }

    [Fact]
    public async Task CancellationDuringCopyRemovesPartialAudioAndAllowsRetry()
    {
        string source = CreateSource();
        byte[] expected = File.ReadAllBytes(source);
        var repository = new SqliteStoryRepository(DatabasePath);
        var storage = new PodcastAudioStorage(AppDataDirectory, repository);
        using var cancellation = new CancellationTokenSource();
        await using (var input = new CancelAfterFirstBuffer(source, cancellation))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => storage.StageAsync(input, ".wav", cancellation.Token));
            Assert.True(input.CopiedFirstBuffer);
        }
        Assert.Empty(Directory.GetFiles(PodcastDirectory, "episode-*"));
        Assert.Empty(await repository.GetEpisodeSummariesAsync());
        Assert.Equal(expected, File.ReadAllBytes(source));

        using var retry = await storage.StageAsync(source);
        Assert.Equal(expected, File.ReadAllBytes(retry.AudioPath));
        retry.Dispose();
        Assert.False(File.Exists(retry.AudioPath));
    }

    [Fact]
    public async Task FailedDatabaseSaveReclaimsPublishedAudioAndCanBeRetried()
    {
        string source = CreateSource();
        byte[] expected = File.ReadAllBytes(source);
        var repository = new SqliteStoryRepository(DatabasePath);
        var observedRepository = new ObserveSaveRepository(repository, relativePath =>
        {
            Assert.Equal(expected, File.ReadAllBytes(Path.Combine(AppDataDirectory, relativePath)));
            return Task.CompletedTask;
        });
        var storage = new PodcastAudioStorage(AppDataDirectory, observedRepository);
        Assert.Empty(await repository.GetEpisodeSummariesAsync());
        ExecuteSql("""
            CREATE TRIGGER RejectPodcastSentence BEFORE INSERT ON PodcastSentences
            WHEN NEW.Position = 1 BEGIN SELECT RAISE(ABORT, 'Simulated save failure'); END;
            """);

        using var staged = await storage.StageAsync(source);
        await Assert.ThrowsAsync<SqliteException>(() => staged.SaveAsync("Episodio", Transcript));
        Assert.Empty(Directory.GetFiles(PodcastDirectory, "episode-*"));
        Assert.Empty(await repository.GetEpisodeSummariesAsync());
        Assert.Equal(0L, ExecuteSql("SELECT COUNT(*) FROM PodcastSentences;"));
        Assert.Equal(expected, File.ReadAllBytes(source));

        ExecuteSql("DROP TRIGGER RejectPodcastSentence;");
        using var retry = await storage.StageAsync(source);
        var saved = await retry.SaveAsync("Episodio", Transcript);
        Assert.Equal(saved, Assert.Single(await repository.GetEpisodeSummariesAsync()));
    }

    [Fact]
    public async Task RecoveryWaitsForAConcurrentSaveToPublishItsEpisode()
    {
        string source = CreateSource();
        var publishedAudio = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var commit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repository = new SqliteStoryRepository(DatabasePath);
        var observedRepository = new ObserveSaveRepository(repository, relativePath =>
        {
            publishedAudio.SetResult(relativePath);
            return commit.Task;
        });
        var storage = new PodcastAudioStorage(AppDataDirectory, observedRepository);
        var reopened = new SqliteStoryRepository(DatabasePath);
        var recovery = new PodcastAudioStorage(AppDataDirectory, reopened);
        using var staged = await storage.StageAsync(source);
        Task<PodcastEpisodeSummary> save = staged.SaveAsync("Episodio", Transcript);
        Task cleanup;
        try
        {
            string relativePath = await publishedAudio.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(File.Exists(storage.GetAudioPath(relativePath)));
            Assert.Empty(await reopened.GetEpisodeSummariesAsync());
            cleanup = recovery.CleanupAsync();
            Assert.False(cleanup.IsCompleted);
        }
        finally { commit.SetResult(); }

        var summary = await save;
        await cleanup;
        Assert.True(File.Exists(recovery.GetAudioPath(summary.RelativeAudioPath)));
        Assert.Equal(summary, Assert.Single(await reopened.GetEpisodeSummariesAsync()));
    }

    [Fact]
    public async Task RestartReclaimsAbandonedAudioAndPreservesActiveSavedAndUnrelatedFiles()
    {
        string source = CreateSource();
        var repository = new SqliteStoryRepository(DatabasePath);
        var storage = new PodcastAudioStorage(AppDataDirectory, repository);
        using var staged = await storage.StageAsync(source);
        var saved = await staged.SaveAsync("Guardado", Transcript);
        string savedPath = storage.GetAudioPath(saved.RelativeAudioPath);
        using var active = await storage.StageAsync(source);
        Assert.NotEqual(staged.AudioPath, active.AudioPath);

        string abandoned = Path.Combine(PodcastDirectory, $"episode-{Guid.NewGuid():N}.part.wav");
        string orphan = Path.Combine(PodcastDirectory, $"episode-{Guid.NewGuid():N}.m4a");
        string unrelated = Path.Combine(PodcastDirectory, "episode-personal.part.wav");
        string nested = Path.Combine(PodcastDirectory, "other", Path.GetFileName(abandoned));
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        foreach (string path in new[] { abandoned, orphan, unrelated, nested })
            File.Copy(source, path);

        var reopened = new SqliteStoryRepository(DatabasePath);
        var recovery = new PodcastAudioStorage(AppDataDirectory, reopened);
        await recovery.CleanupAsync();
        await recovery.CleanupAsync();

        Assert.False(File.Exists(abandoned));
        Assert.False(File.Exists(orphan));
        Assert.Equal(saved, Assert.Single(await reopened.GetEpisodeSummariesAsync()));
        byte[] original = File.ReadAllBytes(source);
        foreach (string path in new[] { savedPath, active.AudioPath, unrelated, nested })
            Assert.Equal(original, File.ReadAllBytes(path));
        var second = await active.SaveAsync("Segundo", Transcript);
        Assert.NotEqual(saved.RelativeAudioPath, second.RelativeAudioPath);
    }

    [Fact]
    public async Task CleanupPreservesCopiesWhenDatabaseReadFailsAndCanBeRetried()
    {
        string source = CreateSource();
        var repository = new SqliteStoryRepository(DatabasePath);
        var storage = new PodcastAudioStorage(AppDataDirectory, repository);
        using var staged = await storage.StageAsync(source);
        var saved = await staged.SaveAsync("Guardado", Transcript);
        string savedPath = storage.GetAudioPath(saved.RelativeAudioPath);
        string orphan = Path.Combine(PodcastDirectory, $"episode-{Guid.NewGuid():N}.wav");
        File.Copy(source, orphan);

        ExecuteSql("ALTER TABLE PodcastEpisodes RENAME TO UnavailableEpisodes;");
        await Assert.ThrowsAsync<SqliteException>(storage.CleanupAsync);
        Assert.True(File.Exists(savedPath));
        Assert.True(File.Exists(orphan));

        ExecuteSql("ALTER TABLE UnavailableEpisodes RENAME TO PodcastEpisodes;");
        await storage.CleanupAsync();
        Assert.True(File.Exists(savedPath));
        Assert.False(File.Exists(orphan));
    }

    [Fact]
    public async Task DeletionCanBeRetriedAfterDatabaseAndFileFailures()
    {
        string source = CreateSource();
        var repository = new SqliteStoryRepository(DatabasePath);
        var storage = new PodcastAudioStorage(AppDataDirectory, repository);
        using var first = await storage.StageAsync(source);
        using var second = await storage.StageAsync(source);
        var removed = await first.SaveAsync("Borrar", Transcript);
        var kept = await second.SaveAsync("Guardar", Transcript);
        string removedPath = storage.GetAudioPath(removed.RelativeAudioPath);
        ExecuteSql("""
            CREATE TRIGGER RejectPodcastDelete BEFORE DELETE ON PodcastEpisodes
            BEGIN SELECT RAISE(ABORT, 'Simulated database delete failure'); END;
            """);

        await Assert.ThrowsAsync<SqliteException>(() => storage.DeleteEpisodeAsync(removed.Id));
        Assert.True(File.Exists(removedPath));
        Assert.Equal(Transcript, (await repository.GetEpisodeAsync(removed.Id))!.Sentences);
        ExecuteSql("DROP TRIGGER RejectPodcastDelete;");

        if (OperatingSystem.IsWindows())
        {
            // A viewer still holding the Windows file open prevents removal.
            using var inUse = File.OpenRead(removedPath);
            await Assert.ThrowsAsync<PodcastAudioCleanupException>(() => storage.DeleteEpisodeAsync(removed.Id));
            Assert.True(File.Exists(removedPath));
            Assert.Null(await repository.GetEpisodeAsync(removed.Id));
        }

        var reopened = new SqliteStoryRepository(DatabasePath);
        var retry = new PodcastAudioStorage(AppDataDirectory, reopened);
        await retry.DeleteEpisodeAsync(removed.Id);
        Assert.False(File.Exists(removedPath));
        Assert.Null(await reopened.GetEpisodeAsync(removed.Id));
        Assert.Equal((long)Transcript.Length, ExecuteSql("SELECT COUNT(*) FROM PodcastSentences;"));
        Assert.Equal(kept, Assert.Single(await reopened.GetEpisodeSummariesAsync()));
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(retry.GetAudioPath(kept.RelativeAudioPath)));
    }

    private string CreateSource(string extension = ".wav")
    {
        Directory.CreateDirectory(_directory);
        string source = Path.Combine(_directory, $"source{extension}");
        string? fixtures = Environment.GetEnvironmentVariable("SPANISHREADER_PODCAST_AUDIO_FIXTURES");
        if (string.IsNullOrEmpty(fixtures))
            File.WriteAllBytes(source, Enumerable.Range(0, 256).Select(value => (byte)value).ToArray());
        else
            File.Copy(Path.Combine(fixtures, "spanish" + extension.ToLowerInvariant()), source);
        return source;
    }

    private object? ExecuteSql(string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath, Pooling = false, ForeignKeys = true
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed class CancelAfterFirstBuffer(string path, CancellationTokenSource cancellation)
        : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true)
    {
        public bool CopiedFirstBuffer { get; private set; }

        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[16];
            await ReadExactlyAsync(buffer, cancellationToken);
            await destination.WriteAsync(buffer, cancellationToken);
            await destination.FlushAsync(cancellationToken);
            CopiedFirstBuffer = true;
            cancellation.Cancel();
            await base.CopyToAsync(destination, bufferSize, cancellationToken);
        }
    }

    private sealed class ObserveSaveRepository(IPodcastRepository repository, Func<string, Task> observe) : IPodcastRepository
    {
        public async Task<PodcastEpisodeSummary> AddEpisodeAsync(
            string title, string relativeAudioPath, IReadOnlyList<PodcastSentence> sentences, string? podcastTitle = null)
        {
            await observe(relativeAudioPath);
            return await repository.AddEpisodeAsync(title, relativeAudioPath, sentences, podcastTitle);
        }

        public Task<PodcastEpisodeSummary?> UpdateEpisodeTitlesAsync(long episodeId, string title, string? podcastTitle) =>
            repository.UpdateEpisodeTitlesAsync(episodeId, title, podcastTitle);
        public Task<IReadOnlyList<PodcastEpisodeSummary>> GetEpisodeSummariesAsync() => repository.GetEpisodeSummariesAsync();
        public Task<PodcastEpisode?> GetEpisodeAsync(long episodeId) => repository.GetEpisodeAsync(episodeId);
        public Task DeleteEpisodeAsync(long episodeId) => repository.DeleteEpisodeAsync(episodeId);
    }
}
