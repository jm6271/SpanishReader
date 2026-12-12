using CommunityToolkit.Mvvm.ComponentModel;
using SpanishReader.Core.Models;
using SpanishReader.Core.Services;

namespace SpanishReader.Core.ViewModels;

public partial class WhisperSettingsViewModel : ObservableObject
{
    private readonly WhisperModelService _service;
    private readonly SemaphoreSlim _selectionRefresh = new(1, 1);

    public WhisperSettingsViewModel(WhisperModelService service)
    {
        _service = service;
        Models = WhisperModelCatalog.Models.Select(model =>
            new WhisperModelViewModel(model, service, RefreshSelectionAsync)).ToArray();
    }

    public IReadOnlyList<WhisperModelViewModel> Models { get; }

    [ObservableProperty]
    public partial string SelectionStatus { get; private set; } = "Loading model selection…";

    public async Task RefreshAsync()
    {
        foreach (var model in Models)
        {
            if (!model.IsBusy) model.RefreshInstallation();
        }
        await RefreshSelectionAsync();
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
