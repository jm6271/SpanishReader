using SpanishReader.Core.Abstractions;
using Windows.Storage.Pickers;

namespace SpanishReader.Services;

internal sealed class PodcastAudioPicker : IPodcastAudioPicker
{
    public async Task<string?> PickAudioAsync()
    {
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
        picker.FileTypeFilter.Add(".mp3");
        picker.FileTypeFilter.Add(".m4a");
        picker.FileTypeFilter.Add(".wav");
        var file = await picker.PickSingleFileAsync();
        return file is null ? null : file.Path ?? string.Empty;
    }
}
