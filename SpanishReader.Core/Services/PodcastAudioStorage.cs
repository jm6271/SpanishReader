using System.Diagnostics;
using SpanishReader.Core.Abstractions;
using SpanishReader.Core.Models;

namespace SpanishReader.Core.Services;

/// <summary>Coordinates app-owned podcast audio copies with the episode repository.</summary>
public sealed class PodcastAudioStorage(string appDataDirectory, IPodcastRepository repository)
{
    private const string DirectoryName = "podcasts";
    private const string FilePrefix = "episode-";
    private const string StagedSuffix = ".part";
    private readonly string _directory = Path.Combine(Path.GetFullPath(appDataDirectory), DirectoryName);
    private readonly IPodcastRepository _repository = repository;

    /// <summary>Copies the source for decoding. Dispose the returned lease when processing ends.</summary>
    public async Task<StagedAudio> StageAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 81920, useAsync: true);
        return await StageAsync(source, Path.GetExtension(sourcePath), cancellationToken).ConfigureAwait(false);
    }

    internal async Task<StagedAudio> StageAsync(Stream source, string extension, CancellationToken cancellationToken)
    {
        extension = extension.ToLowerInvariant();
        if (!IsSupportedExtension(extension))
            throw new ArgumentException("Select an MP3, M4A, or WAV file.", nameof(extension));

        string stem = $"{FilePrefix}{Guid.NewGuid():N}";
        string stagedPath = Path.Combine(_directory, stem + StagedSuffix + extension);
        string fileName = stem + extension;
        FileStream destination;
        using (await AcquireStorageLockAsync(cancellationToken).ConfigureAwait(false))
        {
            // Establish the file and its sharing mode before recovery can see it.
            destination = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read,
                bufferSize: 81920, useAsync: true);
        }

        FileStream? lease = null;
        try
        {
            await using (destination.ConfigureAwait(false))
            {
                await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                // Hand off to a read handle before closing the writer. Decoding can
                // open the path independently and recovery sees a continuous lease.
                lease = File.Open(stagedPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            }
            return new StagedAudio(this, lease, stagedPath, fileName);
        }
        catch
        {
            lease?.Dispose();
            TryDeleteStagedFile(stagedPath);
            throw;
        }
    }

    public string GetAudioPath(string relativeAudioPath)
    {
        ArgumentNullException.ThrowIfNull(relativeAudioPath);
        string normalized = relativeAudioPath.Replace('\\', '/');
        string prefix = DirectoryName + "/";
        if (!normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            !IsManagedFileName(normalized[prefix.Length..], out bool staged) || staged)
            throw new ArgumentException("A saved podcast audio path is required.", nameof(relativeAudioPath));

        return Path.Combine(_directory, normalized[prefix.Length..]);
    }

    /// <summary>Removes the episode, then reclaims audio without a remaining database reference.</summary>
    public async Task DeleteEpisodeAsync(long episodeId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(episodeId);
        using var storageLock = await AcquireStorageLockAsync().ConfigureAwait(false);
        // If SQLite fails, the visible episode still has its audio. If file cleanup
        // fails after the commit, repeating the deletion or recovery can reclaim it.
        await _repository.DeleteEpisodeAsync(episodeId).ConfigureAwait(false);
        try
        {
            await CleanupLockedAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            throw new PodcastAudioCleanupException(exception);
        }
    }

    /// <summary>Reclaims abandoned staged copies and audio with no saved episode.</summary>
    public async Task CleanupAsync()
    {
        if (!Directory.Exists(_directory))
            return;

        using var storageLock = await AcquireStorageLockAsync().ConfigureAwait(false);
        await CleanupLockedAsync().ConfigureAwait(false);
    }

    private async Task CleanupLockedAsync()
    {
        var candidates = Directory.EnumerateFiles(_directory, FilePrefix + "*", new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        }).Where(path => IsManagedFileName(Path.GetFileName(path), out _)).ToArray();
        if (candidates.Length == 0)
            return;

        // Get a fresh snapshot while holding the same lock as a save. A database
        // failure leaves all files in place for the next recovery attempt.
        var episodes = await _repository.GetEpisodeSummariesAsync().ConfigureAwait(false);
        var referenced = episodes.Select(episode => episode.RelativeAudioPath.Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var failures = new List<Exception>();
        foreach (string path in candidates)
        {
            string fileName = Path.GetFileName(path);
            if (referenced.Contains($"{DirectoryName}/{fileName}"))
                continue;

            try
            {
                if (Path.GetFileNameWithoutExtension(fileName).EndsWith(StagedSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        // An exclusive open fails while another import owns this staged copy.
                        using var probe = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
                    }
                    catch (IOException exception) when (IsSharingViolation(exception)) { continue; }
                    catch (FileNotFoundException) { continue; }
                }
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failures.Add(exception);
            }
        }
        if (failures.Count != 0)
            throw new IOException("Some podcast audio files could not be cleaned up. Retry cleanup.",
                new AggregateException(failures));
    }

    private async Task<FileStream> AcquireStorageLockAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Directory.CreateDirectory(_directory);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The podcast directory points to another location.");

        // The stable lock serializes file/SQLite transitions even across app instances.
        string path = Path.Combine(_directory, ".storage.lock");
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException exception) when (IsSharingViolation(exception))
            {
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsSharingViolation(IOException exception) => OperatingSystem.IsWindows()
        ? exception.HResult == unchecked((int)0x80070020) // ERROR_SHARING_VIOLATION
        : exception.HResult is 11 or 35; // EWOULDBLOCK on Linux or macOS

    private static bool IsSupportedExtension(string extension) => extension is ".mp3" or ".m4a" or ".wav";

    private static bool IsManagedFileName(string name, out bool staged)
    {
        string extension = Path.GetExtension(name);
        string stem = name[..(name.Length - extension.Length)];
        staged = stem.EndsWith(StagedSuffix, StringComparison.OrdinalIgnoreCase);
        if (staged)
            stem = stem[..^StagedSuffix.Length];
        return IsSupportedExtension(extension.ToLowerInvariant()) &&
            stem.Length == FilePrefix.Length + 32 && stem.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParseExact(stem.AsSpan(FilePrefix.Length), "N", out _);
    }

    private static void TryDeleteStagedFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Preserve a copy/processing failure or cancellation. Recovery can retry this file.
            Trace.TraceWarning("Could not remove staged podcast audio: {0}", exception);
        }
    }

    public sealed class StagedAudio : IDisposable
    {
        private readonly PodcastAudioStorage _storage;
        private readonly string _fileName;
        private FileStream? _lease;

        internal StagedAudio(PodcastAudioStorage storage, FileStream lease, string audioPath, string fileName)
        {
            _storage = storage;
            _lease = lease;
            AudioPath = audioPath;
            _fileName = fileName;
        }

        public string AudioPath { get; }

        /// <summary>Moves the audio into place, then publishes its episode and transcript. Consumes this lease.</summary>
        public async Task<PodcastEpisodeSummary> SaveAsync(string title, IReadOnlyList<PodcastSentence> sentences,
            string? podcastTitle = null)
        {
            using var storageLock = await _storage.AcquireStorageLockAsync().ConfigureAwait(false);
            var lease = Interlocked.Exchange(ref _lease, null);
            ObjectDisposedException.ThrowIf(lease is null, this);
            string relativePath = $"{DirectoryName}/{_fileName}";
            try
            {
                lease.Dispose();
                File.Move(AudioPath, Path.Combine(_storage._directory, _fileName));
                return await _storage._repository.AddEpisodeAsync(title, relativePath, sentences, podcastTitle).ConfigureAwait(false);
            }
            catch
            {
                // Consult SQLite before removing published audio, even when a save
                // reported an error. Any leftover copy is eligible for later recovery.
                try { await _storage.CleanupLockedAsync().ConfigureAwait(false); }
                catch (Exception exception) { Trace.TraceWarning("Could not clean up podcast audio: {0}", exception); }
                throw;
            }
        }

        public void Dispose()
        {
            var lease = Interlocked.Exchange(ref _lease, null);
            if (lease is null)
                return;

            lease.Dispose();
            TryDeleteStagedFile(AudioPath);
        }
    }
}
