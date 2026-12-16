using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;
using SpanishReader.Core.ViewModels;
using static SpanishReader.Core.Models.WhisperModelId;

namespace SpanishReader.Core.Tests;

public sealed class WhisperModelTests : IDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("whisper-model-tests-");

    [Fact]
    public async Task SelectionPersistsIndependentlyOfDownloadsAndDeletions()
    {
        using var client = new HttpClient(new ModelHandler(RespondWithModel));
        var models = Open(client);

        Assert.Equal(SmallQ5, models.SelectedModel);
        Assert.False(models.IsInstalled(SmallQ5));
        await Assert.ThrowsAsync<FileNotFoundException>(() => models.SelectAsync(BaseQ5));
        await models.DownloadAsync(BaseQ5);
        Assert.Equal(SmallQ5, models.SelectedModel);
        await models.SelectAsync(BaseQ5);
        await models.DownloadAsync(SmallQ5);

        models = Open(client);
        Assert.Equal(BaseQ5, models.SelectedModel);
        Assert.True(models.IsInstalled(SmallQ5));
        Assert.True(models.IsInstalled(BaseQ5));
        await models.DeleteAsync(SmallQ5);
        Assert.False(models.IsInstalled(SmallQ5));
        Assert.Equal(BaseQ5, models.SelectedModel);
        await models.DownloadAsync(SmallQ5);

        await models.DeleteAsync(BaseQ5);
        models = Open(client);
        Assert.Null(models.SelectedModel);
        Assert.False(models.IsInstalled(BaseQ5));
        Assert.True(models.IsInstalled(SmallQ5));
        await Assert.ThrowsAsync<InvalidOperationException>(() => models.AcquireSelectedModelAsync());
        await models.DownloadAsync(BaseQ5);
        Assert.Null(Open(client).SelectedModel);
    }

    [Fact]
    public async Task StatusReadWaitsForPreferenceUpdate()
    {
        using var client = new HttpClient(new ModelHandler(RespondWithModel));
        var models = Open(client);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<WhisperModelId?> read;
        using (HoldPreferenceLock())
        {
            read = Task.Run(() =>
            {
                started.SetResult();
                return models.SelectedModel;
            });
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<TimeoutException>(async () => await read.WaitAsync(TimeSpan.FromMilliseconds(100)));

            // Commit the preference as the process that currently owns the lock.
            File.WriteAllText(Path.Combine(_data.FullName, "whisper-model.txt"), nameof(BaseQ5));
        }

        Assert.Equal(BaseQ5, await read.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task SelectionAndDeletionFromSeparateServicesRespectTheSharedLock()
    {
        using var client = new HttpClient(new ModelHandler(RespondWithModel));
        var deleting = Open(client);
        var selecting = Open(client);
        await deleting.DownloadAsync(SmallQ5);
        await selecting.DownloadAsync(BaseQ5);
        await deleting.SelectAsync(SmallQ5);

        Task delete;
        Task select;
        using (HoldPreferenceLock())
        {
            delete = deleting.DeleteAsync(SmallQ5);
            select = selecting.SelectAsync(BaseQ5);
            Assert.False(delete.IsCompleted);
            Assert.False(select.IsCompleted);
            Assert.True(deleting.IsInstalled(SmallQ5));
        }

        // Either lock acquisition order must leave the newer model selected.
        await Task.WhenAll(delete, select).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(deleting.IsInstalled(SmallQ5));
        Assert.Equal(BaseQ5, Open(client).SelectedModel);
    }

    [Fact]
    public async Task ExternallyMissingFileLeavesTheSavedSelectionAvailableForRepair()
    {
        using var client = new HttpClient(new ModelHandler(RespondWithModel));
        var models = Open(client);
        await models.DownloadAsync(BaseQ5);
        await models.SelectAsync(BaseQ5);
        File.Delete(ModelPath(BaseQ5));

        models = Open(client);
        Assert.Equal(BaseQ5, models.SelectedModel);
        Assert.False(models.IsInstalled(BaseQ5));
        var error = await Assert.ThrowsAsync<FileNotFoundException>(() => models.AcquireSelectedModelAsync());
        Assert.Equal(ModelPath(BaseQ5), error.FileName);

        await models.DownloadAsync(BaseQ5);
        using var lease = await models.AcquireSelectedModelAsync();
        Assert.Equal(BaseQ5, lease.ModelId);
    }

    [Fact]
    public async Task DeleteFailureRetainsChoiceAndCanBeRetried()
    {
        if (!OperatingSystem.IsWindows()) return; // Windows enforces delete sharing on open files.
        using var client = new HttpClient(new ModelHandler(RespondWithModel));
        var models = Open(client);
        await models.DownloadAsync(BaseQ5);
        await models.SelectAsync(BaseQ5);

        using (File.OpenRead(ModelPath(BaseQ5)))
            await Assert.ThrowsAnyAsync<IOException>(() => models.DeleteAsync(BaseQ5));

        models = Open(client);
        Assert.Equal(BaseQ5, models.SelectedModel);
        Assert.True(models.IsInstalled(BaseQ5));
        await models.DeleteAsync(BaseQ5);
        Assert.Null(Open(client).SelectedModel);
    }

    [Fact]
    public async Task LeasesKeepTheirModelReadableAndPreventDeletionUntilAllImportsReleaseIt()
    {
        using var client = new HttpClient(new ModelHandler(RespondWithModel));
        var models = Open(client);
        await models.DownloadAsync(SmallQ5);
        await models.DownloadAsync(BaseQ5);
        using var first = await models.AcquireSelectedModelAsync();
        using var second = await models.AcquireSelectedModelAsync();

        await models.SelectAsync(BaseQ5);
        using var next = await models.AcquireSelectedModelAsync();
        Assert.Equal(BaseQ5, next.ModelId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => models.DeleteAsync(BaseQ5));
        Assert.Equal(SmallQ5, second.ModelId);
        Assert.Equal(Payload(SmallQ5), await File.ReadAllBytesAsync(second.ModelPath));
        Assert.True(models.IsInUse(SmallQ5));

        first.Dispose();
        first.Dispose();
        await Assert.ThrowsAsync<InvalidOperationException>(() => models.DeleteAsync(SmallQ5));
        Assert.True(models.IsInstalled(SmallQ5));

        second.Dispose();
        Assert.False(models.IsInUse(SmallQ5));
        await models.DeleteAsync(SmallQ5);
        Assert.False(models.IsInstalled(SmallQ5));
        Assert.Equal(BaseQ5, models.SelectedModel);
    }

    [Fact]
    public async Task InterruptedDownloadRemainsUnavailableAndResumesOnRetry()
    {
        byte[] bytes = Payload(SmallQ5);
        using var client = new HttpClient(new ModelHandler(request =>
        {
            if (request.Headers.Range is null)
            {
                var interrupted = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes[..3]) };
                interrupted.Content.Headers.ContentLength = bytes.Length;
                return interrupted;
            }

            Assert.Equal(3, request.Headers.Range.Ranges.Single().From);
            var resumed = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(bytes[3..]) };
            resumed.Content.Headers.ContentRange = new ContentRangeHeaderValue(3, bytes.Length - 1, bytes.Length);
            return resumed;
        }));
        var models = Open(client);

        await Assert.ThrowsAsync<IOException>(() => models.DownloadAsync(SmallQ5));
        Assert.False(models.IsInstalled(SmallQ5));
        await Assert.ThrowsAsync<FileNotFoundException>(() => models.AcquireSelectedModelAsync());
        await Open(client).DownloadAsync(SmallQ5);
        Assert.True(models.IsInstalled(SmallQ5));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(ModelPath(SmallQ5)));
    }

    [Fact]
    public async Task PartialDownloadCanBeDiscardedAfterRestartWithoutClearingSelection()
    {
        using var client = new HttpClient(new ModelHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2]) };
            response.Content.Headers.ContentLength = 10;
            return response;
        }));
        var settings = new WhisperSettingsViewModel(Open(client));
        var small = settings.Models.Single(model => model.Id == SmallQ5);
        await small.DownloadCommand.ExecuteAsync(null);
        Assert.True(small.CanDelete);
        Assert.False(small.CanSelect);

        settings = new WhisperSettingsViewModel(Open(client));
        await settings.RefreshAsync();
        small = settings.Models.Single(model => model.Id == SmallQ5);
        Assert.True(small.CanDelete);
        Assert.Equal("Resume download", small.DownloadLabel);
        await small.DeleteCommand.ExecuteAsync(null);
        Assert.False(File.Exists(ModelPath(SmallQ5) + ".partial"));
        Assert.False(small.CanDelete);
        Assert.True(small.IsSelected);
        Assert.Equal("Download", small.DownloadLabel);
    }

    [Fact]
    public async Task DiscardFromStaleSettingsPreservesNewInstallation()
    {
        using var client = new HttpClient(new ModelHandler(RespondWithModel));
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath(SmallQ5))!);
        File.WriteAllBytes(ModelPath(SmallQ5) + ".partial", Payload(SmallQ5));
        var settings = new WhisperSettingsViewModel(Open(client));
        await settings.RefreshAsync();
        var small = settings.Models.Single(model => model.Id == SmallQ5);
        Assert.True(small.CanDelete);
        await Open(client).DownloadAsync(SmallQ5);
        await small.DeleteCommand.ExecuteAsync(null);
        Assert.True(small.IsInstalled);
        Assert.True(small.IsSelected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SeparateServicesSerializeOperationsOnlyForTheSameModel(bool delete)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var first = new HttpClient(new ModelHandler(async (request, token) =>
        {
            started.SetResult();
            await release.Task.WaitAsync(token);
            return RespondWithModel(request);
        }));
        using var second = new HttpClient(new ModelHandler(request =>
        {
            Assert.Equal(WhisperModelCatalog.Models.Single(m => m.Id == BaseQ5).DownloadUrl, request.RequestUri?.AbsoluteUri);
            return RespondWithModel(request);
        }));
        var download = Open(first).DownloadAsync(SmallQ5);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var other = Open(second);
        var pending = delete ? other.DeleteAsync(SmallQ5) : other.DownloadAsync(SmallQ5);
        try
        {
            await other.DownloadAsync(BaseQ5).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(pending.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(download, pending).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(!delete, other.IsInstalled(SmallQ5));
    }

    [Fact]
    public async Task CancelledDownloadWithAllBytesCanVerifyAndInstallOnRetryWithoutNetwork()
    {
        using var client = new HttpClient(new ModelHandler(RespondWithModel));
        var models = Open(client);
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress(value =>
        {
            if (value.Received == value.Total) cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => models.DownloadAsync(SmallQ5, progress, cancellation.Token));
        Assert.False(models.IsInstalled(SmallQ5));

        using var offline = new HttpClient(new ModelHandler(_ => throw new InvalidOperationException("Unexpected download request.")));
        await Open(offline).DownloadAsync(SmallQ5);
        Assert.True(models.IsInstalled(SmallQ5));
        Assert.False(File.Exists(ModelPath(SmallQ5) + ".partial"));
    }

    [Fact]
    public async Task InvalidHashDoesNotInstallOrChangeSelection()
    {
        using var client = new HttpClient(new ModelHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[Payload(BaseQ5).Length])
        }));
        var models = Open(client);

        await Assert.ThrowsAsync<InvalidDataException>(() => models.DownloadAsync(BaseQ5));
        Assert.False(models.IsInstalled(BaseQ5));
        Assert.False(File.Exists(ModelPath(BaseQ5) + ".partial"));
        Assert.Equal(SmallQ5, models.SelectedModel);
    }

    [Fact]
    public async Task SettingsCanCancelAndRetryOneModelWithoutChangingTheSelection()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        using var client = new HttpClient(new ModelHandler(async (request, cancellationToken) =>
        {
            if (++attempts == 1)
            {
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return attempts == 2 ? new(HttpStatusCode.ServiceUnavailable) : RespondWithModel(request);
        }));
        var settings = new WhisperSettingsViewModel(Open(client));
        await settings.RefreshAsync();
        var small = settings.Models.Single(model => model.Id == SmallQ5);
        var other = settings.Models.Single(model => model.Id == BaseQ5);

        var download = other.DownloadCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(other.IsDownloading);
        Assert.True(small.CanDownload);
        other.CancelDownloadCommand.Execute(null);
        await download;
        Assert.Equal("Download paused", other.Status);
        Assert.True(other.CanDownload);
        Assert.False(other.IsInstalled);

        await other.DownloadCommand.ExecuteAsync(null);
        Assert.Equal("Retry download", other.DownloadLabel);
        Assert.NotEmpty(other.ErrorMessage);
        await other.DownloadCommand.ExecuteAsync(null);
        Assert.True(other.IsInstalled);
        Assert.Empty(other.ErrorMessage);
        Assert.True(other.CanSelect);
        Assert.True(small.IsSelected);
    }

    [Fact]
    public async Task SettingsShowsTheSavedChoiceAndRefreshesAfterDeletingIt()
    {
        using var client = new HttpClient(new ModelHandler(RespondWithModel));
        var settings = new WhisperSettingsViewModel(Open(client));
        await settings.RefreshAsync();
        var small = settings.Models.Single(model => model.Id == SmallQ5);
        var other = settings.Models.Single(model => model.Id == BaseQ5);

        Assert.True(small.IsSelected);
        Assert.False(small.IsInstalled);
        await small.DownloadCommand.ExecuteAsync(null);
        await other.DownloadCommand.ExecuteAsync(null);
        await other.SelectCommand.ExecuteAsync(null);
        Assert.True(other.IsSelected);
        Assert.False(small.IsSelected);

        settings = new WhisperSettingsViewModel(Open(client));
        await settings.RefreshAsync();
        other = settings.Models.Single(model => model.Id == BaseQ5);
        Assert.True(other.IsSelected);
        Assert.True(other.CanDelete);
        await other.DeleteCommand.ExecuteAsync(null);
        Assert.Equal("No model selected", settings.SelectionStatus);
        Assert.False(other.IsInstalled);
        Assert.True(settings.Models.Single(model => model.Id == SmallQ5).IsInstalled);

        settings = new WhisperSettingsViewModel(Open(client));
        await settings.RefreshAsync();
        Assert.Equal("No model selected", settings.SelectionStatus);
    }

    private WhisperModelService Open(HttpClient client) => new(client, _data.FullName,
        WhisperModelCatalog.Models.Select(model => model with
        {
            DownloadSizeBytes = Payload(model.Id).Length,
            Sha256 = Convert.ToHexStringLower(SHA256.HashData(Payload(model.Id)))
        }));

    private string ModelPath(WhisperModelId id) => Path.Combine(_data.FullName, "Models", "Whisper",
        WhisperModelCatalog.Models.Single(model => model.Id == id).FileName);

    private FileStream HoldPreferenceLock() =>
        File.Open(Path.Combine(_data.FullName, "whisper-model.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private static byte[] Payload(WhisperModelId id) => Encoding.UTF8.GetBytes($"Test model for {id}");

    private static HttpResponseMessage RespondWithModel(HttpRequestMessage request)
    {
        var model = WhisperModelCatalog.Models.Single(model => model.DownloadUrl == request.RequestUri?.AbsoluteUri);
        return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload(model.Id)) };
    }

    public void Dispose() => _data.Delete(recursive: true);

    private sealed class ModelHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public ModelHandler(Func<HttpRequestMessage, HttpResponseMessage> send)
            : this((request, _) => Task.FromResult(send(request))) { }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private sealed class InlineProgress(Action<(long Received, long? Total)> report) : IProgress<(long Received, long? Total)>
    {
        public void Report((long Received, long? Total) value) => report(value);
    }
}
