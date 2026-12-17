using System.Globalization;
using Microsoft.Data.Sqlite;
using SpanishReader.Core.Models;

namespace SpanishReader.Core.Services;

public sealed partial class SqliteStoryRepository
{
    public Task<PodcastEpisodeSummary> AddEpisodeAsync(
        string title, string relativeAudioPath, IReadOnlyList<PodcastSentence> sentences, string? podcastTitle = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(relativeAudioPath);
        ArgumentNullException.ThrowIfNull(sentences);

        // Validate Windows path components even when running Core outside Windows.
        // Empty components reject roots, and trailing dots/spaces can alias other paths on Windows.
        if (relativeAudioPath.Split('/', '\\').Any(part =>
            string.IsNullOrWhiteSpace(part) || part.EndsWith('.') || part.EndsWith(' ') ||
            part.IndexOfAny([':', '\0']) >= 0))
            throw new ArgumentException("A relative audio path without traversal is required.", nameof(relativeAudioPath));

        // Snapshot the collection before dispatching work. Each sentence is immutable.
        var transcript = sentences.ToArray();
        if (transcript.Length == 0 || transcript.Any(sentence =>
            sentence is null || string.IsNullOrWhiteSpace(sentence.SpanishText) ||
            string.IsNullOrWhiteSpace(sentence.EnglishText) ||
            sentence.Start < TimeSpan.Zero || sentence.End <= sentence.Start))
            throw new ArgumentException("A complete translated transcript with valid timings is required.", nameof(sentences));

        var dateAdded = DateTime.UtcNow;
        title = title.Trim();
        podcastTitle = NormalizePodcastTitle(podcastTitle);
        return ExecuteAsync(connection =>
        {
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO PodcastEpisodes (Title, RelativeAudioPath, DateAdded, PodcastTitle)
                VALUES ($title, $audioPath, $date, $podcastTitle) RETURNING Id;
                """;
            command.Parameters.AddWithValue("$title", title);
            command.Parameters.AddWithValue("$podcastTitle", (object?)podcastTitle ?? DBNull.Value);
            command.Parameters.AddWithValue("$audioPath", relativeAudioPath);
            command.Parameters.AddWithValue("$date", dateAdded.ToString("O", CultureInfo.InvariantCulture));
            var episodeId = (long)command.ExecuteScalar()!;

            command.CommandText = """
                INSERT INTO PodcastSentences (EpisodeId, Position, SpanishText, EnglishText, StartTicks, EndTicks)
                VALUES ($episodeId, $position, $spanish, $english, $start, $end);
                """;
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$episodeId", episodeId);
            var positionParameter = command.Parameters.Add("$position", SqliteType.Integer);
            var spanishParameter = command.Parameters.Add("$spanish", SqliteType.Text);
            var englishParameter = command.Parameters.Add("$english", SqliteType.Text);
            var startParameter = command.Parameters.Add("$start", SqliteType.Integer);
            var endParameter = command.Parameters.Add("$end", SqliteType.Integer);
            for (var position = 0; position < transcript.Length; position++)
            {
                var sentence = transcript[position];
                positionParameter.Value = position;
                spanishParameter.Value = sentence.SpanishText;
                englishParameter.Value = sentence.EnglishText;
                startParameter.Value = sentence.Start.Ticks;
                endParameter.Value = sentence.End.Ticks;
                command.ExecuteNonQuery();
            }

            // A failed sentence insert rolls back the episode and all prior sentences.
            transaction.Commit();
            return new PodcastEpisodeSummary(episodeId, title, relativeAudioPath, dateAdded, podcastTitle);
        });
    }

    public Task<PodcastEpisodeSummary?> UpdateEpisodeTitlesAsync(long episodeId, string title, string? podcastTitle)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(episodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        return ExecuteAsync<PodcastEpisodeSummary?>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE PodcastEpisodes SET Title = $title, PodcastTitle = $podcastTitle
                WHERE Id = $id
                RETURNING Id, Title, RelativeAudioPath, DateAdded, PodcastTitle;
                """;
            command.Parameters.AddWithValue("$id", episodeId);
            command.Parameters.AddWithValue("$title", title.Trim());
            command.Parameters.AddWithValue("$podcastTitle", (object?)NormalizePodcastTitle(podcastTitle) ?? DBNull.Value);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadEpisodeSummary(reader) : null;
        });
    }

    public Task<IReadOnlyList<PodcastEpisodeSummary>> GetEpisodeSummariesAsync() =>
        ExecuteAsync<IReadOnlyList<PodcastEpisodeSummary>>(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT Id, Title, RelativeAudioPath, DateAdded, PodcastTitle
                FROM PodcastEpisodes ORDER BY DateAdded DESC, Id DESC;
                """;
            using var reader = command.ExecuteReader();
            var summaries = new List<PodcastEpisodeSummary>();
            while (reader.Read())
                summaries.Add(ReadEpisodeSummary(reader));
            return summaries;
        });

    public Task<PodcastEpisode?> GetEpisodeAsync(long episodeId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(episodeId);
        return ExecuteAsync<PodcastEpisode?>(connection =>
        {
            using var command = connection.CreateCommand();
            // One query keeps the metadata and transcript in the same read snapshot.
            command.CommandText = """
                SELECT e.Id, e.Title, e.RelativeAudioPath, e.DateAdded, e.PodcastTitle,
                       s.SpanishText, s.EnglishText, s.StartTicks, s.EndTicks
                FROM PodcastEpisodes e JOIN PodcastSentences s ON s.EpisodeId = e.Id
                WHERE e.Id = $id ORDER BY s.Position;
                """;
            command.Parameters.AddWithValue("$id", episodeId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
                return null;

            var summary = ReadEpisodeSummary(reader);
            var sentences = new List<PodcastSentence>();
            do
            {
                sentences.Add(new PodcastSentence(reader.GetString(5), reader.GetString(6),
                    TimeSpan.FromTicks(reader.GetInt64(7)), TimeSpan.FromTicks(reader.GetInt64(8))));
            } while (reader.Read());
            return new PodcastEpisode(summary, sentences.AsReadOnly());
        });
    }

    public Task DeleteEpisodeAsync(long episodeId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(episodeId);
        return ExecuteAsync(connection =>
        {
            using var command = connection.CreateCommand();
            // SQLite removes the transcript through the episode's cascade constraint.
            command.CommandText = "DELETE FROM PodcastEpisodes WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", episodeId);
            return command.ExecuteNonQuery();
        });
    }

    private static PodcastEpisodeSummary ReadEpisodeSummary(SqliteDataReader reader) =>
        new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
            DateTime.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            reader.IsDBNull(4) ? null : reader.GetString(4));

    private static string? NormalizePodcastTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) ? null : title.Trim();
}
