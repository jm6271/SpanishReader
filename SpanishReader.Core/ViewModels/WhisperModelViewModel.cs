using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;

namespace SpanishReader.Core.ViewModels;

public partial class WhisperModelViewModel
    (WhisperModelDefinition definition, WhisperModelService service, Func<Task> refreshSelection) : ObservableObject
{
    private CancellationTokenSource? _downloadCancellation;
    private bool _retryDelete;

    public WhisperModelId Id => definition.Id;
    public string Name => definition.DisplayName;
    public string DownloadSize => $"{definition.DownloadSizeBytes / (1024.0 * 1024):N0} MiB download";
    public string DownloadActionName => $"{DownloadLabel} {Name}";
    public string CancelActionName => $"Cancel {Name} download";
    public string SelectActionName => $"Select {Name}";
    public string DeleteActionName => $"Delete {Name}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status), nameof(CanDownload), nameof(CanSelect), nameof(CanDelete))]
    public partial bool IsInstalled { get; private set; } = service.IsInstalled(definition.Id);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDelete))]
    public partial bool HasPartialDownload { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelect), nameof(CanDelete))]
    public partial bool IsSelected { get; internal set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanDownload), nameof(CanSelect), nameof(CanDelete))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty] public partial bool IsDownloading { get; private set; }
    [ObservableProperty] public partial double ProgressPercent { get; private set; }
    [ObservableProperty] public partial string ErrorMessage { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadActionName))]
    public partial string DownloadLabel { get; private set; } = "Download";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    private partial string DownloadStatus { get; set; } = "Not downloaded";

    public string Status => IsInstalled ? "Downloaded" : DownloadStatus;
    public bool CanDownload => !IsBusy && !IsInstalled;
    public bool CanSelect => !IsBusy && IsInstalled && !IsSelected;
    public bool CanDelete => !IsBusy && (IsInstalled || HasPartialDownload || (_retryDelete && IsSelected));

    internal void RefreshInstallation()
    {
        bool installed = service.IsInstalled(Id);
        bool partial = service.HasPartialDownload(Id);
        if (installed == IsInstalled && partial == HasPartialDownload) return;

        HasPartialDownload = partial;
        IsInstalled = installed;
        // Keep the specific failure or cancellation feedback from the current attempt.
        if (partial && !installed && IsDownloading) return;
        DownloadStatus = partial ? "Download paused" : "Not downloaded";
        DownloadLabel = partial ? "Resume download" : "Download";
    }

    [RelayCommand]
    private async Task DownloadAsync()
    {
        if (!CanDownload) return;

        using var cancellation = new CancellationTokenSource();
        _downloadCancellation = cancellation;
        IsBusy = true;
        IsDownloading = true;
        ErrorMessage = string.Empty;
        ProgressPercent = 0;
        DownloadStatus = "Downloading…";
        try
        {
            var progress = new Progress<(long Received, long? Total)>(value =>
            {
                // A queued callback can run after this download has ended or been retried.
                if (!ReferenceEquals(_downloadCancellation, cancellation)) return;
                ProgressPercent = Math.Clamp(100.0 * value.Received / definition.DownloadSizeBytes, 0, 100);
                DownloadStatus = ProgressPercent >= 100 ? "Verifying download…" : $"Downloading… {ProgressPercent:0}%";
            });
            await service.DownloadAsync(Id, progress, cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            DownloadLabel = "Resume download";
            DownloadStatus = "Download paused";
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException
            or UnauthorizedAccessException or OperationCanceledException)
        {
            DownloadLabel = "Retry download";
            DownloadStatus = "Download failed";
            ErrorMessage = exception is OperationCanceledException ? "The download request timed out." : exception.Message;
        }
        finally
        {
            _downloadCancellation = null;
            RefreshInstallation();
            IsDownloading = false;
            if (IsInstalled) ProgressPercent = 100;
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CancelDownload() => _downloadCancellation?.Cancel();

    [RelayCommand]
    private Task SelectAsync() => CanSelect ? UpdateModelAsync(() => service.SelectAsync(Id)) : Task.CompletedTask;

    [RelayCommand]
    private Task DeleteAsync()
    {
        if (!CanDelete) return Task.CompletedTask;
        if (!IsInstalled && HasPartialDownload)
            return UpdateModelAsync(() => service.DiscardPartialAsync(Id));

        return UpdateModelAsync(() => service.DeleteAsync(Id), isDelete: true);
    }

    private async Task UpdateModelAsync(Func<Task> action, bool isDelete = false)
    {
        IsBusy = true;
        ErrorMessage = string.Empty;
        try
        {
            await action();
            _retryDelete = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ErrorMessage = exception.Message;
            // Deleting the file can succeed before saving the cleared choice fails.
            if (isDelete) _retryDelete = true;
        }
        finally
        {
            RefreshInstallation();
            await refreshSelection();
            IsBusy = false;
        }
    }
}
