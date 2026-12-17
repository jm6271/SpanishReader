using Microsoft.Data.Sqlite;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;

namespace SpanishReader.Core.Tests;

public sealed class PodcastRepositoryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SpanishReader.Tests", Guid.NewGuid().ToString("N"));
    private string DatabasePath => Path.Combine(_directory, "SpanishReader.db");
    private const string AudioPath = "podcasts/episodio.m4a";
    private static PodcastSentence[] Transcript =>
    [
        new("  ¡Hola, señor!\r\n", "Hello, sir!", TimeSpan.FromTicks(1), TimeSpan.FromSeconds(2)),
        new("¿Cómo estás?", "How are you?", TimeSpan.FromSeconds(4.5), TimeSpan.FromSeconds(6)),
        new("Adiós.", "Goodbye.", TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(7))
    ];

    [Fact]
    public async Task VersionFourMigrationPreservesStoriesTranslationsAndBundleLedger()
    {
        const string bundleFile = "a2-la-casa-al-final-del-camino.json";
        var bundles = Path.Combine(_directory, "BundledStories");
        Directory.CreateDirectory(bundles);
        var shippedBundle = Path.Combine(bundles, bundleFile);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "BundledStories", bundleFile), shippedBundle);
        var sample = BundledStoryContent.Deserialize(File.ReadAllText(shippedBundle));
        CreateVersionFourDatabase(sample.Id);

        // Opening with the shipped bundle present also verifies that the old ledger
        // still prevents the app from importing a previously offered story again.
        var repository = new SqliteStoryRepository(DatabasePath, bundles);
        Assert.Empty(await repository.GetEpisodeSummariesAsync());
        var transcript = Transcript;
        var saved = await repository.AddEpisodeAsync("  El episodio  ", AudioPath, transcript);

        // Each operation closes its connection. Create a new repository to run
        // initialization again against the migrated database.
        var reopened = new SqliteStoryRepository(DatabasePath, bundles);
        var story = Assert.Single(await reopened.GetAllAsync());
        Assert.Equal(42, story.Id);
        Assert.Equal("Título", story.Title);
        Assert.Equal("Title", story.EnglishTitle);
        Assert.Equal(CEFR.B2, story.Level);
        Assert.Equal("María", story.Author);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), story.DateAdded);
        var sentence = Assert.Single(story.Sentences);
        Assert.Equal(81, sentence.Id);
        Assert.Equal(story.Id, sentence.StoryId);
        Assert.Equal(0, sentence.Position);
        Assert.Equal("Hola.", sentence.SpanishText);
        Assert.Equal("Hello.", sentence.EnglishText);
        Assert.Equal(sample.Id, QueryScalar("SELECT BundleId FROM ImportedBundledStories;"));
        Assert.Equal(6L, QueryScalar("PRAGMA user_version;"));
        Assert.Null(QueryScalar("PRAGMA foreign_key_check;"));
        Assert.Equal(saved, Assert.Single(await reopened.GetEpisodeSummariesAsync()));
        Assert.Equal("El episodio", saved.Title);
        Assert.Equal(AudioPath, saved.RelativeAudioPath);
        var episode = Assert.IsType<PodcastEpisode>(await reopened.GetEpisodeAsync(saved.Id));
        Assert.Equal(saved, episode.Summary);
        Assert.Equal(DateTimeKind.Utc, episode.Summary.DateAdded.Kind);
        Assert.Equal(transcript, episode.Sentences);
    }

    [Fact]
    public async Task FreshDatabaseAndRepeatedOpenSupportBothRepositoryContracts()
    {
        Assert.False(File.Exists(DatabasePath));
        IPodcastRepository repository = new SqliteStoryRepository(DatabasePath);
        Assert.Empty(await repository.GetEpisodeSummariesAsync());
        Assert.Equal(6L, QueryScalar("PRAGMA user_version;"));

        var before = DateTime.UtcNow;
        var first = await repository.AddEpisodeAsync("Primero", AudioPath, Transcript);
        var second = await repository.AddEpisodeAsync("Segundo", "podcasts/segundo.wav", [Transcript[2]]);
        Assert.InRange(first.DateAdded, before, DateTime.UtcNow);
        Assert.True(first.Id > 0);
        Assert.True(second.Id > first.Id);

        var reopened = new SqliteStoryRepository(DatabasePath);
        Assert.Empty(await reopened.GetAllAsync());
        Assert.Equal(new[] { second, first }, await reopened.GetEpisodeSummariesAsync());
        var episode = Assert.IsType<PodcastEpisode>(await reopened.GetEpisodeAsync(second.Id));
        Assert.Equal(second, episode.Summary);
        Assert.Equal(Transcript[2], Assert.Single(episode.Sentences));
        Assert.Null(await reopened.GetEpisodeAsync(long.MaxValue));
    }

    [Fact]
    public async Task VersionFiveEpisodesCanBeEditedAndClearedWithoutChangingAudioOrTranscript()
    {
        var transcript = Transcript;
        var original = await new SqliteStoryRepository(DatabasePath).AddEpisodeAsync("Episodio", AudioPath, transcript);
        // Restore the version-five podcast schema while keeping a populated episode and transcript.
        ExecuteSql("ALTER TABLE PodcastEpisodes DROP COLUMN PodcastTitle; PRAGMA user_version = 5;");

        var repository = new SqliteStoryRepository(DatabasePath);
        Assert.Equal(original, Assert.Single(await repository.GetEpisodeSummariesAsync()));
        Assert.Equal(6L, QueryScalar("PRAGMA user_version;"));

        var updated = original with { Title = "Nuevo episodio", PodcastTitle = "Mi podcast" };
        Assert.Equal(updated, await repository.UpdateEpisodeTitlesAsync(original.Id, " Nuevo episodio ", " Mi podcast "));
        var reopened = new SqliteStoryRepository(DatabasePath);
        Assert.Equal(updated, Assert.Single(await reopened.GetEpisodeSummariesAsync()));
        var episode = Assert.IsType<PodcastEpisode>(await reopened.GetEpisodeAsync(original.Id));
        Assert.Equal(updated, episode.Summary);
        Assert.Equal(transcript, episode.Sentences);

        var cleared = updated with { PodcastTitle = null };
        Assert.Equal(cleared, await reopened.UpdateEpisodeTitlesAsync(original.Id, updated.Title, " \t "));
        Assert.Equal(cleared, Assert.Single(await reopened.GetEpisodeSummariesAsync()));
        Assert.Null(await reopened.UpdateEpisodeTitlesAsync(long.MaxValue, updated.Title, null));
    }

    [Fact]
    public async Task FailedSecondSentenceInsertRollsBackEpisodeAndCanBeRetried()
    {
        var repository = new SqliteStoryRepository(DatabasePath);
        await repository.GetEpisodeSummariesAsync();
        ExecuteSql("""
            CREATE TRIGGER RejectSecondPodcastSentence BEFORE INSERT ON PodcastSentences
            WHEN NEW.Position = 1 BEGIN SELECT RAISE(ABORT, 'Simulated storage failure'); END;
            """);

        await Assert.ThrowsAsync<SqliteException>(() => repository.AddEpisodeAsync("Episodio", AudioPath, Transcript));
        var reopened = new SqliteStoryRepository(DatabasePath);
        Assert.Empty(await reopened.GetEpisodeSummariesAsync());
        Assert.Equal(0L, QueryScalar("SELECT COUNT(*) FROM PodcastEpisodes;"));
        Assert.Equal(0L, QueryScalar("SELECT COUNT(*) FROM PodcastSentences;"));

        ExecuteSql("DROP TRIGGER RejectSecondPodcastSentence;");
        var saved = await repository.AddEpisodeAsync("Episodio", AudioPath, Transcript);
        Assert.Equal(saved, Assert.Single(await reopened.GetEpisodeSummariesAsync()));
        Assert.Equal(3L, QueryScalar("SELECT COUNT(*) FROM PodcastSentences;"));
    }

    [Theory]
    [InlineData("/podcasts/episodio.m4a")]
    [InlineData(@"C:\podcasts\episodio.m4a")]
    [InlineData(@"podcasts\..\episodio.m4a")]
    public void RejectsAudioPathsOutsideTheStorageRoot(string path)
    {
        var repository = new SqliteStoryRepository(DatabasePath);
        Assert.Throws<ArgumentException>("relativeAudioPath", () =>
        {
            _ = repository.AddEpisodeAsync("Episodio", path, Transcript);
        });
        Assert.False(File.Exists(DatabasePath));
    }

    private void CreateVersionFourDatabase(string bundleId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE Stories (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Title TEXT NOT NULL,
                EnglishTitle TEXT NOT NULL DEFAULT '',
                Level TEXT NOT NULL CHECK (Level IN ('A1', 'A2', 'B1', 'B2', 'C1', 'C2')),
                Author TEXT NOT NULL DEFAULT '',
                DateAdded TEXT NOT NULL
            );
            CREATE TABLE StorySentences (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                StoryId INTEGER NOT NULL REFERENCES Stories(Id) ON DELETE CASCADE,
                Position INTEGER NOT NULL CHECK (Position >= 0),
                SpanishText TEXT NOT NULL CHECK (length(trim(SpanishText)) > 0),
                EnglishText TEXT NOT NULL DEFAULT '',
                UNIQUE (StoryId, Position)
            );
            CREATE TABLE ImportedBundledStories (BundleId TEXT PRIMARY KEY NOT NULL);
            INSERT INTO Stories VALUES (42, 'Título', 'Title', 'B2', 'María', '2026-01-01T00:00:00.0000000Z');
            INSERT INTO StorySentences VALUES (81, 42, 0, 'Hola.', 'Hello.');
            INSERT INTO ImportedBundledStories VALUES ($bundleId);
            PRAGMA user_version = 4;
            """;
        command.Parameters.AddWithValue("$bundleId", bundleId);
        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(_directory);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath, Pooling = false, ForeignKeys = true
        }.ToString());
        connection.Open();
        return connection;
    }

    private void ExecuteSql(string sql)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private object? QueryScalar(string sql)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose()
    {
        // Only this test instance's generated directory is ever removed.
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
