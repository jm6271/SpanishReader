using SpanishReader.Core.Services;
using SpanishReader.Core.ViewModels;

namespace SpanishReader.Core.Tests;

public sealed class WhisperDeviceSettingsTests : IDisposable
{
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("whisper-device-tests-");

    [Fact]
    public void AutoPrefersDedicatedGraphicsAndManualChoiceUsesTheCurrentOrdinal()
    {
        var intel = new WhisperGpu(0, "intel", "Intel", false);
        var nvidia = new WhisperGpu(1, "nvidia", "NVIDIA", true);
        WhisperGpu[] connected = [intel, nvidia];
        var settings = new WhisperDeviceSettings(_data.FullName, () => new(connected));

        Assert.Equal(1, settings.Resolve().GpuIndex);
        settings.Save(settings.ReadOptions().Options.Single(option => option.Name == "Intel"));
        connected = [nvidia with { Index = 0 }, intel with { Index = 1 }];

        var reopened = new WhisperDeviceSettings(_data.FullName, () => new(connected));
        Assert.Equal(new WhisperDeviceSelection(1, "Intel"), reopened.Resolve());

        connected = [nvidia with { Index = 0 }];
        Assert.Null(reopened.Resolve().GpuIndex);
        Assert.Contains("Intel", reopened.Resolve().Notice);
        Assert.False(reopened.ReadOptions().Selected.IsAvailable);

        connected = [intel];
        Assert.Equal(new WhisperDeviceSelection(0, "Intel"), reopened.Resolve());
        reopened.Save(WhisperDeviceSettings.Cpu);
        Assert.Equal(WhisperDeviceSelection.Cpu, reopened.Resolve());
    }

    [Fact]
    public void AnAmbiguousSavedDeviceFallsBackToCpu()
    {
        var gpu = new WhisperGpu(0, "same-model", "GPU", true);
        WhisperGpu[] connected = [gpu];
        var settings = new WhisperDeviceSettings(_data.FullName, () => new(connected));
        settings.Save(settings.ReadOptions().Options.Single(option => option.Name == "GPU"));

        connected = [gpu, gpu with { Index = 1 }];

        Assert.Null(settings.Resolve().GpuIndex);
        Assert.False(settings.ReadOptions().Selected.IsAvailable);
    }

    [Fact]
    public async Task UnavailablePreferenceIsDisplayedOutsideTheChoicesAndCannotReplaceCpu()
    {
        using var client = new HttpClient();
        var models = new WhisperModelService(client, _data.FullName);
        var gpu = new WhisperGpu(0, "nvidia", "NVIDIA", true);
        WhisperGpuDiscovery discovery = new([gpu]);
        var settings = new WhisperDeviceSettings(_data.FullName, () => discovery);
        var manualChoice = settings.ReadOptions().Options.Single(option => option.Name == "NVIDIA");
        settings.Save(manualChoice);

        discovery = new([], RequiresRestart: true);
        var viewModel = new WhisperSettingsViewModel(models, settings);
        await viewModel.RefreshAsync();

        Assert.Null(viewModel.SelectedDevice);
        Assert.Equal("NVIDIA (unavailable)", viewModel.DevicePlaceholder);
        Assert.Contains("Restart SpanishReader", viewModel.DeviceNotice);
        Assert.DoesNotContain(viewModel.DeviceOptions, option => option.Id == manualChoice.Id);
        Assert.Equal(manualChoice.Id, settings.ReadOptions().Selected.Id);
        Assert.Null(settings.Resolve().GpuIndex);
        Assert.Contains("Restart SpanishReader", settings.Resolve().Notice);

        viewModel.SelectedDevice = WhisperDeviceSettings.Cpu;
        viewModel.SelectedDevice = manualChoice with { IsAvailable = false };

        Assert.Equal(WhisperDeviceSettings.Cpu, viewModel.SelectedDevice);
        Assert.Equal(WhisperDeviceSettings.Cpu, settings.ReadOptions().Selected);
        Assert.Empty(viewModel.DevicePlaceholder);
    }

    [Fact]
    public void DiscoveryIsRetriedWhenAnEarlierCheckFoundNoDevices()
    {
        var discovery = new WhisperGpuDiscovery([]);
        var settings = new WhisperDeviceSettings(_data.FullName, () => discovery);
        Assert.Null(settings.Resolve().GpuIndex);
        Assert.Equal(2, settings.ReadOptions().Options.Count);

        discovery = new([new(3, "nvidia", "NVIDIA", true)]);

        Assert.Equal(3, settings.Resolve().GpuIndex);
        Assert.Contains(settings.ReadOptions().Options, option => option.Name == "NVIDIA");
    }

    public void Dispose() => _data.Delete(recursive: true);
}
