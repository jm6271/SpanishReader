namespace SpanishReader.Core.Models;

/// <summary>A bounded window of normalized mono audio on the original episode timeline.</summary>
public readonly record struct PodcastAudioWindow(long StartSample, ReadOnlyMemory<float> Samples)
{
    public const int SampleRate = 16_000;
    public const int MaxSamples = 60 * SampleRate;
    public const int TicksPerSample = (int)(TimeSpan.TicksPerSecond / SampleRate);
}
