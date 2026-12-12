using SpanishReader.Core.Models;

namespace SpanishReader.Core.Services;

/// <summary>Manages installed Whisper models and the saved choice for new imports.</summary>
public sealed class WhisperModelService
{
    private const string NoSelection = "none";
    private readonly string _preferencePath;
    private readonly string _preferenceLockPath;
    private readonly Dictionary<WhisperModelId, ModelFiles> _models;

    public WhisperModelService(HttpClient client, string appDataDirectory)
        : this(client, appDataDirectory, WhisperModelCatalog.Models) { }

    internal WhisperModelService(HttpClient client, string appDataDirectory, IEnumerable<WhisperModelDefinition> models)
    {
        string root = Path.GetFullPath(appDataDirectory);
        _preferencePath = Path.Combine(root, "whisper-model.txt");
        _preferenceLockPath = Path.Combine(root, "whisper-model.lock");
        _models = models.ToDictionary(model => model.Id, model => new ModelFiles(new ModelDownloadService(client,
            Path.Combine(root, "Models", "Whisper", model.FileName), model.Sha256, downloadUrl: model.DownloadUrl,
            expectedSizeBytes: model.DownloadSizeBytes)));
    }

    public WhisperModelId? SelectedModel => GetSelectedModelAsync().GetAwaiter().GetResult();

    public async Task<WhisperModelId?> GetSelectedModelAsync(CancellationToken cancellationToken = default)
    {
        using var preferenceLock = await AcquirePreferenceLockAsync(cancellationToken).ConfigureAwait(false);
        return ReadSelection();
    }

    public bool IsInstalled(WhisperModelId id) => _models[id].Download.IsInstalled;
    public bool IsInUse(WhisperModelId id) => Volatile.Read(ref _models[id].LeaseCount) > 0;

    public async Task DownloadAsync(WhisperModelId id, IProgress<(long Received, long? Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ModelFiles model = _models[id];
        await model.OperationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await model.Download.DownloadAsync(progress, cancellationToken).ConfigureAwait(false); }
        finally { model.OperationGate.Release(); }
    }

    public async Task SelectAsync(WhisperModelId id, CancellationToken cancellationToken = default)
    {
        using var preferenceLock = await AcquirePreferenceLockAsync(cancellationToken).ConfigureAwait(false);
        if (!IsInstalled(id))
            throw MissingModel(_models[id].Download.ModelPath);

        SaveSelection(id);
    }

    /// <summary>Keep this lease for the full import to keep its model available.</summary>
    public async Task<WhisperModelLease> AcquireSelectedModelAsync(CancellationToken cancellationToken = default)
    {
        using var preferenceLock = await AcquirePreferenceLockAsync(cancellationToken).ConfigureAwait(false);
        var id = ReadSelection() ?? throw new InvalidOperationException("Select a Whisper model in Settings.");
        ModelFiles model = _models[id];
        string path = model.Download.ModelPath;
        FileStream file;
        try
        {
            // Whisper opens the path independently. Sharing reads lets it load the
            // model while Windows keeps other processes from replacing or removing it.
            file = File.OpenRead(path);
        }
        catch (FileNotFoundException) { throw MissingModel(path); }
        catch (DirectoryNotFoundException) { throw MissingModel(path); }

        Interlocked.Increment(ref model.LeaseCount);
        return new WhisperModelLease(id, file, () => Interlocked.Decrement(ref model.LeaseCount));
    }

    public async Task DeleteAsync(WhisperModelId id, CancellationToken cancellationToken = default)
    {
        ModelFiles model = _models[id];
        // Wait for this model's download before taking the shared preference lock.
        await model.OperationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var preferenceLock = await AcquirePreferenceLockAsync(cancellationToken).ConfigureAwait(false);
            if (IsInUse(id))
                throw new InvalidOperationException("The Whisper model is in use by an import.");

            // Keep the check, deletion, and preference update together so another
            // instance cannot select a different model between them.
            bool clearSelection = ReadSelection() == id;
            await model.Download.DeleteAsync(cancellationToken).ConfigureAwait(false);
            if (clearSelection)
                SaveSelection(null);
        }
        finally { model.OperationGate.Release(); }
    }

    private async Task<FileStream> AcquirePreferenceLockAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_preferenceLockPath)!);
        // Keep a stable lock file beside the replaceable preference file. Closing
        // the handle releases the lock, including when the owning process exits.
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return File.Open(_preferenceLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException exception) when (OperatingSystem.IsWindows()
                ? exception.HResult == unchecked((int)0x80070020) // ERROR_SHARING_VIOLATION
                : exception.HResult is 11 or 35) // EWOULDBLOCK on Linux or macOS
            {
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private WhisperModelId? ReadSelection()
    {
        try
        {
            string stored = File.ReadAllText(_preferencePath).Trim();
            return Enum.TryParse<WhisperModelId>(stored, out var model) && _models.ContainsKey(model)
                && stored == model.ToString() ? model : null;
        }
        // A missing preference is the first-run default. A saved "none" survives restarts.
        catch (FileNotFoundException) { return WhisperModelCatalog.DefaultModel; }
    }

    private void SaveSelection(WhisperModelId? model)
    {
        // Write beside the preference before replacing it so a failed write leaves
        // the previous choice intact. An already absent model can be deleted again.
        string temporaryPath = _preferencePath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, model?.ToString() ?? NoSelection);
            File.Move(temporaryPath, _preferencePath, overwrite: true);
        }
        catch
        {
            // Keep the original error if the failed write also left inaccessible debris.
            try { File.Delete(temporaryPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static FileNotFoundException MissingModel(string path) =>
        new("Download this Whisper model or select another installed model in Settings.", path);

    private sealed class ModelFiles(ModelDownloadService download)
    {
        public ModelDownloadService Download { get; } = download;
        public SemaphoreSlim OperationGate { get; } = new(1, 1);
        public int LeaseCount;
    }
}

public sealed class WhisperModelLease : IDisposable
{
    private FileStream? _file;
    private readonly Action _release;

    internal WhisperModelLease(WhisperModelId modelId, FileStream file, Action release)
    {
        ModelId = modelId;
        ModelPath = file.Name;
        _file = file;
        _release = release;
    }

    public WhisperModelId ModelId { get; }
    public string ModelPath { get; }

    public void Dispose()
    {
        var file = Interlocked.Exchange(ref _file, null);
        if (file is null) return;

        try { file.Dispose(); }
        finally { _release(); }
    }
}
