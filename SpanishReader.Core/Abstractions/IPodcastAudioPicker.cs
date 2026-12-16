namespace SpanishReader.Core.Abstractions;

public interface IPodcastAudioPicker
{
    /// <summary>
    /// Returns a local audio path, an empty string if the selected file has no local path,
    /// or null if the picker was dismissed.
    /// </summary>
    Task<string?> PickAudioAsync();
}
