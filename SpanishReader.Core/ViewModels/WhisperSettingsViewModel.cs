using CommunityToolkit.Mvvm.ComponentModel;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;

namespace SpanishReader.Core.ViewModels;

public partial class WhisperSettingsViewModel : ObservableObject
{
    private readonly WhisperModelService _service;
    private readonly WhisperDeviceSettings? _devices;
    private readonly SemaphoreSlim _selectionRefresh = new(1, 1);
    private bool _refreshingDevices;

    public WhisperSettingsViewModel(WhisperModelService service, WhisperDeviceSettings? devices = null)
    {
        _service = service;
        _devices = devices;
        Models = WhisperModelCatalog.Models.Select(model =>
            new WhisperModelViewModel(model, service, RefreshSelectionAsync)).ToArray();
    }

    public IReadOnlyList<WhisperModelViewModel> Models { get; }

    [ObservableProperty]
    public partial string SelectionStatus { get; private set; } = "Loading model selection…";

    [ObservableProperty]
    public partial IReadOnlyList<WhisperDeviceOption> DeviceOptions { get; private set; } = [];

    [ObservableProperty]
    public partial WhisperDeviceOption? SelectedDevice { get; set; }

    [ObservableProperty]
    public partial string DevicePlaceholder { get; private set; } = "Loading devices…";

    [ObservableProperty]
    public partial string DeviceNotice { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string DeviceError { get; private set; } = string.Empty;

    public async Task RefreshAsync()
    {
        foreach (var model in Models)
        {
            if (!model.IsBusy) model.RefreshInstallation();
        }
        await RefreshSelectionAsync();
        if (_devices is null || _refreshingDevices) return;
        _refreshingDevices = true;
        try
        {
            // Loading native libraries and querying the driver can be slow on first use.
            var selection = await Task.Run(_devices.ReadOptions);
            DeviceOptions = selection.Options;
            SelectedDevice = selection.Selected.IsAvailable ? selection.Selected : null;
            DevicePlaceholder = selection.Selected.IsAvailable ? string.Empty : selection.Selected.DisplayName;
            DeviceNotice = selection.Notice ?? string.Empty;
        }
        finally { _refreshingDevices = false; }
    }

    partial void OnSelectedDeviceChanged(WhisperDeviceOption? oldValue, WhisperDeviceOption? newValue)
    {
        if (_devices is null || _refreshingDevices || newValue is null) return;
        if (!newValue.IsAvailable)
        {
            RestoreDevice(oldValue);
            return;
        }
        try
        {
            _devices.Save(newValue);
            DevicePlaceholder = string.Empty;
            DeviceError = string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DeviceError = "The transcription device preference could not be saved.";
            RestoreDevice(oldValue);
        }
    }

    private void RestoreDevice(WhisperDeviceOption? previous)
    {
        _refreshingDevices = true;
        try { SelectedDevice = previous; }
        finally { _refreshingDevices = false; }
    }

    private async Task RefreshSelectionAsync()
    {
        // Apply each read before the next one starts so overlapping model actions
        // cannot publish an older selection after a newer read finishes.
        await _selectionRefresh.WaitAsync();
        try
        {
            var selected = await _service.GetSelectedModelAsync();
            var selectedModel = Models.FirstOrDefault(model => model.Id == selected);
            foreach (var model in Models) model.IsSelected = model == selectedModel;
            SelectionStatus = selectedModel is null ? "No model selected" : $"Selected model: {selectedModel.Name}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            foreach (var model in Models) model.IsSelected = false;
            SelectionStatus = $"Could not read the selected model. {exception.Message}";
        }
        finally { _selectionRefresh.Release(); }
    }
}
